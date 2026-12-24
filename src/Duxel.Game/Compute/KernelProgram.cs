using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Numerics;

namespace Duxel.Game;

internal delegate void KernelRecordWriter(object[] constants, KernelCall call, object? owner, int position);

/// <summary>One loop body as a program for the adapter, for one kind of captured values.</summary>
internal sealed class KernelProgram
{
    /// <summary>Windows resets an adapter that works on one piece for two seconds. Parts stay far below that, also when a loop is
    /// slower than before: this many milliseconds, and no more elements than this.</summary>
    private const int LongestPart = 60, LargestPart = 1 << 18, FirstPart = 1 << 16;

    private readonly KernelShader _shader;
    internal readonly GpuDevice.Program Code;
    internal readonly GpuLoop Report;
    /// <summary>Elements per millisecond, and how many of them have shown it so far.</summary>
    private double _speed, _measured;

    /// <param name="ready">Classes whose static constructor has run.</param>
    public KernelProgram(GpuDevice device, Delegate body, bool flat, GpuLoop report, HashSet<Type> ready)
    {
        Report = report;
        _shader = KernelTranslator.Translate(body, flat, device.Doubles, device.Rays, device.IsIntel, ready);
        foreach (var record in _shader.Classes) KernelCall.Prepare(record);
        PrepareAll(_shader.Root);
        PrepareAll(_shader.Statics);
        try
        {
            Code = new(device, _shader.Code, 24);
        }
        catch (InvalidOperationException error) when (!device.Failed && error is not GpuMemoryException)
        {
            throw new KernelException(char.ToLowerInvariant(error.Message[0]) + error.Message[1..^1], error);
        }

        static void PrepareAll(KernelRecord record)
        {
            KernelCall.Prepare(record);
            foreach (var child in record.Children) PrepareAll(child);
        }
    }

    /// <summary>Collect the captured values. False when the objects are of another kind than those the program was made for.</summary>
    public bool Capture(KernelCall call, object? target)
    {
        call.Begin(_shader);
        call.Child(_shader.Root, target);
        call.Child(_shader.Statics, null);
        call.Rest();
        return !call.Failed;
    }

    public void Run(GpuDevice device, KernelCall call, GpuRun? run, int left, int top, int right, int bottom)
    {
        // The size of a group of elements that the adapter starts together.
        int wide = Report.IsFlat ? 64 : 8, high = Report.IsFlat ? 1 : 8;
        Report.Runs++;
        bool begun = false;
        try
        {
            int rows;
            for (int y = top; y < bottom; y += rows)
            {
                int room = _speed > 0 ? (int)Math.Clamp(_speed * LongestPart, wide * high, LargestPart) : FirstPart;
                int columns = Math.Min(right - left, room / high / wide * wide);
                rows = Math.Min(bottom - y, room / columns / high * high);
                for (int x = left; x < right;)
                {
                    int end = right - x > columns ? x + columns : right;
                    double items = (double)(end - x) * rows;
                    uint captured = device.Capture(call.Words);
                    // Other elements may take much longer than those so far. So the work that is sent together grows step by step.
                    double length = _speed > 0 ? Math.Max(items / _speed, GpuDevice.LongEnough * items / (4 * _measured)) : LongestPart;
                    device.Dispatch(this, run, captured, x, y, end, y + rows, wide, high, length);
                    begun = true;
                    // The first part shows how long the others may be.
                    if (_speed == 0 && (end < right || y + rows < bottom)) device.Finish();
                    x = end;
                }
            }
        }
        catch (GpuMemoryException) when (begun && !device.Failed)
        {
            // The CPU cannot do the rest, because some elements have changed already.
            device.Lose();
            throw;
        }
    }

    internal void Measured(double milliseconds, long items)
    {
        Report.Milliseconds += milliseconds;
        double speed = items / Math.Max(milliseconds, .001);
        _speed = _speed == 0 ? speed : Math.Min(_speed * 1.1, speed);
        _measured += items;
    }

    internal string Describe(uint site) => site <= _shader.Sites.Length ? $"{_shader.Sites[site - 1]}." : "A loop failed.";
}

/// <summary>The captured values of one run.</summary>
internal sealed class KernelCall(GpuDevice device)
{
    private readonly uint[] _words = new uint[KernelTranslator.CapturedWords];
    private readonly Dictionary<object, int> _objects = new(new Identity());
    /// <summary>The elements of arrays that hold references. One array may be used with several element types, such as float[] and object.</summary>
    private readonly Dictionary<(Array Array, Type Element), int> _lists = [];
    private KernelRecord[] _classes = [];
    /// <summary>Objects that have a position but were not written yet.</summary>
    private readonly Queue<(KernelRecord Record, object Value, int At)> _rest = [];
    private int _next;
    /// <summary>The arrays of the object that is being written keep their contents as long as this number. Zero if nobody knows.</summary>
    private int _version;
    /// <summary>The program writes through a ref that may lead to any array.</summary>
    private bool _writesAnything;

    public bool Failed { get; private set; }
    public ReadOnlySpan<uint> Words => _words.AsSpan(0, _next);
    /// <summary>Every array of the run and how the program uses it.</summary>
    public readonly Dictionary<GpuTable, (bool Read, bool Written, bool Summed)> Tables = new(ReferenceEqualityComparer.Instance);
    /// <summary>Copies of ordinary arrays that the run reads.</summary>
    public readonly HashSet<GpuDevice.Buffer> Copies = [];
    /// <summary>The owners of all storage. Another thread may replace an array while the parts of a long loop are recorded.</summary>
    public readonly List<object> Owners = [];
    /// <summary>Triangles that the run sends rays to.</summary>
    public readonly Dictionary<MeshRayScene, GpuDevice.Scene> Scenes = [];

    public void Begin(KernelShader shader)
    {
        Clear();
        Failed = false;
        _writesAnything = shader.WritesAnything;
        _classes = shader.Classes;
        _next = shader.Words;
        _words.AsSpan(0, _next).Clear();
        Put(shader.Nothing, device.Nothing.Address);
    }

    /// <summary>Let go of the captured objects.</summary>
    public void Clear()
    {
        Tables.Clear();
        Copies.Clear();
        Scenes.Clear();
        Owners.Clear();
        _objects.Clear();
        _lists.Clear();
        _rest.Clear();
        _classes = [];
    }

    /// <summary>Write the objects that were found on the way. They may lead to others, such as the next node of a list.</summary>
    public void Rest()
    {
        while (!Failed && _rest.TryDequeue(out var next)) Write(next.Record, next.Value, next.At);
    }

    private void Put(int at, ulong value) => (_words[at], _words[at + 1]) = ((uint)value, (uint)(value >> 32));

    private int Reserve(int words)
    {
        int at = _next;
        if (at + words > _words.Length) throw new KernelException("the loop uses too many captured values");
        _words.AsSpan(at, words).Clear();
        _next += words;
        return at;
    }

    /// <summary>Write an object that is always reached the same way and everything that belongs to it.</summary>
    public void Child(KernelRecord record, object? value)
    {
        if (Failed) return;
        if (!record.Statics && value?.GetType() != record.Type)
        {
            Failed = true;
            return;
        }
        if (value == null && !record.Statics) return;
        if (record.Method != null)
        {
            var called = (Delegate)value!;
            if (called.Method != record.Method || called.GetInvocationList().Length != 1) Failed = true;
            else if (record.Children.Count > 0) Child(record.Children[0], called.Target);
            return;
        }
        Write(record, value, record.Position);
    }

    private void Write(KernelRecord record, object? value, int at)
    {
        int outer = _version;
        _version = (value as MeshRayScene)?.Version ?? 0;
        record.Writer?.Invoke(record.Constants, this, value, at);
        _version = outer;
    }

    /// <summary>The same object has one position. Texts are compared by their content, so equal texts share one.</summary>
    private sealed class Identity : IEqualityComparer<object>
    {
        bool IEqualityComparer<object>.Equals(object? a, object? b) => ReferenceEquals(a, b) || a is string text && b is string other && text == other;
        int IEqualityComparer<object>.GetHashCode(object value) => value is string text ? text.GetHashCode() : RuntimeHelpers.GetHashCode(value);
    }

    /// <summary>Write an object that the program finds by its position. The same object is written once.</summary>
    private int Object(object? value)
    {
        if (value == null) return 0;
        if (_objects.TryGetValue(value, out int known)) return known;
        var family = KernelTranslator.Family(value.GetType());
        var record = System.Array.Find(_classes, c => c.Type == family);
        int at = Reserve(Math.Max(1, record?.Words ?? 1));
        _objects[value] = at;
        if (record != null) _rest.Enqueue((record, value, at));
        return at;
    }

    internal static void Word(KernelCall call, int at, uint value) => call._words[at] = value;
    internal static void Real(KernelCall call, int at, float value) => call._words[at] = BitConverter.SingleToUInt32Bits(value);
    internal static void Long(KernelCall call, int at, ulong value) => call.Put(at, value);
    internal static void Double(KernelCall call, int at, double value) => call.Put(at, BitConverter.DoubleToUInt64Bits(value));
    internal static void Shorter(KernelCall call, int at, double value) => Real(call, at, (float)value);
    internal static void Small(KernelCall call, int at, Half value) => call._words[at] = BitConverter.HalfToUInt16Bits(value);

    internal static void Two(KernelCall call, int at, Vector2 value)
    {
        Real(call, at, value.X);
        Real(call, at + 1, value.Y);
    }

    internal static void Three(KernelCall call, int at, Vector3 value)
    {
        Real(call, at, value.X);
        Real(call, at + 1, value.Y);
        Real(call, at + 2, value.Z);
    }

    internal static void Four(KernelCall call, int at, Vector4 value)
    {
        Three(call, at, value.AsVector3());
        Real(call, at + 3, value.W);
    }

    internal static void Reference(KernelCall call, int at, object? value) => call._words[at] = (uint)call.Object(value);
    internal static void Known(KernelCall call, KernelRecord record, object? value) => call.Child(record, value);

    internal static void List(KernelCall call, int at, Array? value, KernelType type) => call.Array(at, value, type);

    internal static void Table<T>(KernelCall call, int at, GpuArray<T>? value, KernelRecord.Entry entry) where T : unmanaged =>
        call.Table(at, value, entry.Read, entry.Written, entry.Summed);

    private void Table(int at, IGpuArray? array, bool read, bool written, bool summed)
    {
        var table = array?.Table;
        written |= _writesAnything;
        Put(at, table?.Reach(device) ?? device.Nothing.Address);
        _words[at + KernelType.LengthWord] = (uint)(table?.Length ?? 0);
        _words[at + KernelType.PresentWord] = table == null ? 0u : 1;
        Put(at + KernelType.SumWord, summed && table != null ? table.ReachSums(device) : device.Nothing.Address);
        if (table == null) return;
        Owners.Add(array!);
        var known = Tables.GetValueOrDefault(table);
        Tables[table] = (known.Read | read, known.Written | written, known.Summed | summed);
    }

    internal static void Scene(KernelCall call, int at, MeshRayScene? value) => call.Scene(at, value);

    private void Scene(int at, MeshRayScene? value)
    {
        _words[at + KernelType.PresentWord] = value == null ? 0u : 1;
        int count = value?.Finished.Length ?? 0;
        // Shaders do not search a scene without triangles.
        if (count == 0) return;
        var scene = GpuDevice.Scene.Of(device, value!);
        scene.Reserve(count);
        Put(at, scene.Triangles.Address);
        _words[at + KernelType.LengthWord] = (uint)count;
        Put(at + KernelType.TreeWord, scene.Tree.Tree.Address);
        Scenes[value!] = scene;
    }

    private void Array(int at, Array? value, KernelType type)
    {
        _words[at + KernelType.LengthWord] = (uint)(value?.Length ?? 0);
        _words[at + KernelType.PresentWord] = value == null ? 0u : 1;
        for (int i = KernelType.ArrayWords; i < type.Words; i++) _words[at + i] = (uint)(value?.GetLength(i - KernelType.ArrayWords) ?? 0);
        var element = type.Net.GetElementType()!;
        if (!ManagedLayout.Of(element).HoldsReferences)
        {
            Put(at, value == null || value.Length == 0 ? device.Nothing.Address : ArrayCopy.Of(device, value, element, this, _version));
            return;
        }
        // Elements with references lie among the captured values.
        if (value == null || value.Length == 0) return;
        if (_lists.TryGetValue((value, element), out int known))
        {
            _words[at] = (uint)known;
            return;
        }
        var shape = Listed.Of(element, device.Doubles, device.Rays);
        int start = Reserve(shape.Words * value.Length);
        _lists[(value, element)] = start;
        _words[at] = (uint)start;
        foreach (object? item in value)
        {
            shape.Write(this, start, item);
            start += shape.Words;
        }
    }

    /// <summary>How elements with references are written. The words match those of the translator.</summary>
    private sealed class Listed
    {
        private static readonly ConditionalWeakTable<Type, Listed>[] Known = [[], [], [], []];
        /// <summary>The declared type. A field for any object may hold an array or a number, which the program then cannot reach.</summary>
        private readonly Type _type;
        private readonly (FieldInfo Info, Listed Type, int Word)[] _fields = [];
        private readonly bool _doubles, _scene, _table;
        public readonly int Words = 1;

        public static Listed Of(Type type, bool doubles, bool rays) => Known[(doubles ? 1 : 0) + (rays ? 2 : 0)].GetValue(type, t => new(t, doubles, rays));

        private Listed(Type type, bool doubles, bool rays)
        {
            (_type, _doubles, _scene) = (type, doubles, rays && type == typeof(MeshRayScene));
            _table = type.IsGenericType && type.GetGenericTypeDefinition() == typeof(GpuArray<>);
            if (type.IsEnum) type = Enum.GetUnderlyingType(type);
            if (type.IsArray) Words = KernelType.ArrayWords + (type.GetArrayRank() is > 1 and var rank ? rank : 0);
            else if (_scene || _table) Words = KernelType.TableWords;
            else if (type == typeof(Vector2) || type == typeof(long) || type == typeof(ulong) || type == typeof(nint) || type == typeof(nuint)) Words = 2;
            else if (type == typeof(double)) Words = doubles ? 2 : 1;
            else if (type == typeof(Vector3)) Words = 3;
            else if (type == typeof(Vector4)) Words = 4;
            else if (type is { IsValueType: true, IsPrimitive: false } && type != typeof(Half))
            {
                int word = 0;
                var fields = ManagedLayout.Fields(type);
                _fields = new (FieldInfo, Listed, int)[fields.Length];
                for (int i = 0; i < fields.Length; i++)
                {
                    var inner = Of(fields[i].FieldType, doubles, rays);
                    _fields[i] = (fields[i], inner, word);
                    word += inner.Words;
                }
                Words = Math.Max(1, word);
            }
        }

        public void Write(KernelCall call, int at, object? value)
        {
            if (_type.IsArray) call.Array(at, (Array?)value, new(_type, Shape.Array, 0, Words, 0));
            else if (_scene) call.Scene(at, (MeshRayScene?)value);
            else if (_table) call.Table(at, value as IGpuArray, true, true, false);
            else if (!_type.IsValueType) call._words[at] = (uint)call.Object(value);
            else if (Nullable.GetUnderlyingType(_type) != null)
            {
                // Reflection hands over the number itself, or nothing.
                call._words[at] = value == null ? 0u : 1;
                if (value != null) _fields[1].Type.Write(call, at + _fields[1].Word, value);
            }
            else if (_fields.Length > 0) foreach (var (info, type, word) in _fields) type.Write(call, at + word, info.GetValue(value));
            else Number(call, at, _type.IsEnum ? Convert.ChangeType(value!, Enum.GetUnderlyingType(_type)) : value!);
        }

        private void Number(KernelCall call, int at, object value)
        {
            switch (value)
            {
                case Vector2 v:
                    Two(call, at, v);
                    break;
                case Vector3 v:
                    Three(call, at, v);
                    break;
                case Vector4 v:
                    Four(call, at, v);
                    break;
                case float v:
                    Real(call, at, v);
                    break;
                case double v:
                    if (_doubles) Double(call, at, v);
                    else Shorter(call, at, v);
                    break;
                case Half v:
                    Small(call, at, v);
                    break;
                case long v:
                    Long(call, at, (ulong)v);
                    break;
                case ulong v:
                    Long(call, at, v);
                    break;
                case nint v:
                    Long(call, at, (ulong)v);
                    break;
                case nuint v:
                    Long(call, at, v);
                    break;
                case bool v:
                    call._words[at] = v ? 1u : 0;
                    break;
                case char v:
                    call._words[at] = v;
                    break;
                case uint v:
                    call._words[at] = v;
                    break;
                case byte or sbyte or short or ushort or int:
                    call._words[at] = unchecked((uint)Convert.ToInt32(value));
                    break;
            }
        }
    }

    /// <summary>Generate the code that writes the used fields of an object.</summary>
    internal static void Prepare(KernelRecord record)
    {
        if (record.Method != null || record.Entries.Count + record.Children.Count == 0) return;
        var constants = new List<object>();
        var method = new DynamicMethod("Capture", typeof(void), [typeof(object[]), typeof(KernelCall), typeof(object), typeof(int)], typeof(KernelCall).Module, true);
        var il = method.GetILGenerator();
        // Children first: a delegate that leads to another method ends the attempt early.
        foreach (var child in record.Children)
        {
            il.Emit(OpCodes.Ldarg_1);
            Constant(child);
            Read(il, child.Path);
            il.Emit(OpCodes.Call, Find(nameof(Known)));
        }
        foreach (var entry in record.Entries)
        {
            var skip = il.DefineLabel();
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldarg_3);
            il.Emit(OpCodes.Ldc_I4, entry.Word);
            il.Emit(OpCodes.Add);
            if (!record.Fixed && entry.Path[0].DeclaringType != record.Type)
            {
                // A field of a derived class.
                var own = il.DefineLabel();
                il.Emit(OpCodes.Ldarg_2);
                il.Emit(OpCodes.Isinst, entry.Path[0].DeclaringType!);
                il.Emit(OpCodes.Brtrue, own);
                il.Emit(OpCodes.Pop);
                il.Emit(OpCodes.Pop);
                il.Emit(OpCodes.Br, skip);
                il.MarkLabel(own);
            }
            Read(il, entry.Path);
            var type = entry.Type.Net;
            switch (entry.Type.Shape)
            {
                case Shape.Array:
                    Constant(entry.Type);
                    il.Emit(OpCodes.Call, Find(nameof(List)));
                    break;
                case Shape.Table:
                    Constant(entry);
                    il.Emit(OpCodes.Call, Find(nameof(Table)).MakeGenericMethod(type.GetGenericArguments()));
                    break;
                case Shape.Scene:
                    il.Emit(OpCodes.Call, Find(nameof(Scene)));
                    break;
                default:
                    il.Emit(OpCodes.Call, Find(entry.Type.Shape switch
                    {
                        Shape.Object => nameof(Reference),
                        Shape.Long => nameof(Long),
                        Shape.Float => nameof(Real),
                        Shape.Double => entry.Type.Words == 2 ? nameof(Double) : nameof(Shorter),
                        Shape.Vector => entry.Type.Words switch { 2 => nameof(Two), 3 => nameof(Three), _ => nameof(Four) },
                        _ => type == typeof(Half) ? nameof(Small) : nameof(Word)
                    }));
                    break;
            }
            il.MarkLabel(skip);
        }
        il.Emit(OpCodes.Ret);
        record.Constants = [.. constants];
        record.Writer = method.CreateDelegate<KernelRecordWriter>();

        void Constant(object value)
        {
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldc_I4, constants.Count);
            il.Emit(OpCodes.Ldelem_Ref);
            il.Emit(OpCodes.Castclass, value.GetType());
            constants.Add(value);
        }

        static MethodInfo Find(string name) => typeof(KernelCall).GetMethods(BindingFlags.Static | BindingFlags.NonPublic).Single(m => m.Name == name);

        static void Read(ILGenerator il, FieldInfo[] path)
        {
            if (path[0].IsStatic) il.Emit(OpCodes.Ldsfld, path[0]);
            else
            {
                il.Emit(OpCodes.Ldarg_2);
                il.Emit(OpCodes.Castclass, path[0].DeclaringType!);
                il.Emit(OpCodes.Ldfld, path[0]);
            }
            foreach (var field in path.AsSpan(1)) il.Emit(OpCodes.Ldfld, field);
        }
    }
}

/// <summary>An ordinary array that loops read. It is sent again only when its contents changed. The owner may know that from a
/// version, otherwise they are compared.</summary>
internal sealed class ArrayCopy
{
    private static readonly ConditionalWeakTable<Array, ArrayCopy> Known = [];
    private readonly GpuDevice _device;
    private readonly GpuDevice.Buffer _buffer;
    private readonly byte[] _sent;
    /// <summary>The adapter has the values that were sent last.</summary>
    private bool _arrived;
    private int _version;

    private ArrayCopy(GpuDevice device, int size)
    {
        _device = device;
        _buffer = device.Allocate(size, GpuDevice.Storage.Local);
        _sent = new byte[size];
    }

    ~ArrayCopy() => _device.Release(_buffer);

    public static ulong Of(GpuDevice device, Array array, Type element, KernelCall call, int version)
    {
        long size = array.LongLength * ManagedLayout.Of(element).Size;
        if (size > System.Array.MaxLength) throw new KernelException("an array takes more than 2 GB");
        ref byte first = ref System.Runtime.InteropServices.MemoryMarshal.GetArrayDataReference(array);
        var values = System.Runtime.InteropServices.MemoryMarshal.CreateReadOnlySpan(ref first, (int)size);
        if (!Known.TryGetValue(array, out var copy) || copy._device != device)
        {
            copy = new(device, values.Length);
            Known.AddOrUpdate(array, copy);
        }
        if (!copy._arrived || (version == 0 || version != copy._version) && !values.SequenceEqual(copy._sent))
        {
            // Another thread may change the array meanwhile. Because the adapter gets what is kept here, the next loop notices that.
            copy._arrived = false;
            values.CopyTo(copy._sent);
            device.Upload(copy._buffer, copy._sent);
            copy._arrived = true;
        }
        copy._version = version;
        call.Copies.Add(copy._buffer);
        call.Owners.Add(copy);
        return copy._buffer.Address;
    }
}
