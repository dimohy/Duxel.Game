using System.Numerics;
using System.Reflection;

namespace Duxel.Game;

internal sealed partial class KernelTranslator
{
    private readonly List<uint> _early = [];
    private readonly Dictionary<(KernelRecord, int, uint), uint> _earlyValues = [];
    private readonly Dictionary<(KernelRecord, int), uint> _positions = [];
    private readonly List<(int At, KernelRecord Record, int Word)> _later = [];
    /// <summary>Positions that the current run of instructions has compared with null.</summary>
    private readonly HashSet<uint> _checked = [];

    // ---------- Types ----------

    private KernelType TypeOf(Type net)
    {
        if (_types.TryGetValue(net, out var known)) return known;
        var type = Describe(net);
        if (type.HoldsReferences) _blank = Math.Max(_blank, type.Words);
        return _types[net] = type;
    }

    private KernelType Describe(Type net)
    {
        var m = _module;
        if (net.IsEnum)
        {
            var whole = TypeOf(net.GetEnumUnderlyingType());
            return new(net, whole.Shape, whole.Id, whole.Words, whole.Size);
        }
        if (net == typeof(bool) || net == typeof(byte) || net == typeof(sbyte)) return new(net, Shape.Int, m.UInt, 1, 1);
        if (net == typeof(char) || net == typeof(short) || net == typeof(ushort) || net == typeof(Half)) return new(net, Shape.Int, m.UInt, 1, 2);
        if (net == typeof(int) || net == typeof(uint)) return new(net, Shape.Int, m.UInt, 1, 4);
        if (net == typeof(long) || net == typeof(ulong) || net == typeof(nint) || net == typeof(nuint)) return new(net, Shape.Long, m.ULong, 2, 8);
        if (net == typeof(float)) return new(net, Shape.Float, m.Float, 1, 4);
        if (net == typeof(double)) return new(net, Shape.Double, m.Double, _doubles ? 2 : 1, 8);
        if (net == typeof(Vector2)) return new(net, Shape.Vector, m.Vector(m.Float, 2), 2, 8);
        if (net == typeof(Vector3)) return new(net, Shape.Vector, m.Vector(m.Float, 3), 3, 12);
        if (net == typeof(Vector4)) return new(net, Shape.Vector, m.Vector(m.Float, 4), 4, 16);
        if (net.IsByRef || net.IsPointer || net.IsByRefLike || net.IsFunctionPointer) throw new KernelException($"{net.Name} is not available inside the loop");
        if (net.IsArray)
        {
            // The lengths of several dimensions follow the description.
            int rank = net.GetArrayRank();
            return new(net, Shape.Array, m.UInt, KernelType.ArrayWords + (rank > 1 ? rank : 0), 0) { HoldsReferences = true };
        }
        if (net.IsGenericType && net.GetGenericTypeDefinition() == typeof(GpuArray<>))
            return new(net, Shape.Table, m.UInt, KernelType.TableWords, 0) { HoldsReferences = true };
        if (_rays && net == typeof(MeshRayScene)) return new(net, Shape.Scene, m.UInt, KernelType.TableWords, 0) { HoldsReferences = true };
        if (!net.IsValueType) return new(net, Shape.Object, m.UInt, 1, 0) { HoldsReferences = true };

        // Reflection only shows the first of several elements.
        if (net.IsDefined(typeof(System.Runtime.CompilerServices.InlineArrayAttribute), false)) throw new KernelException($"{net.Name} is an array inside a structure");
        var infos = ManagedLayout.Fields(net);
        var layout = ManagedLayout.Of(net);
        var fields = new KernelField[infos.Length];
        int word = 0;
        bool references = false;
        for (int i = 0; i < fields.Length; i++)
        {
            if (infos[i].IsDefined(typeof(System.Runtime.CompilerServices.FixedBufferAttribute), false)) throw new KernelException($"{net.Name}.{infos[i].Name} is an array inside a structure");
            var type = TypeOf(infos[i].FieldType);
            references |= type.HoldsReferences;
            int offset = layout.Offsets[i];
            fields[i] = new(infos[i], type, word, offset);
            word += type.Words;
            for (int k = 0; k < i; k++)
                if (offset < fields[k].Offset + fields[k].Type.Size && fields[k].Offset < offset + type.Size) throw new KernelException($"{net.Name} has fields that share memory");
        }
        uint id = m.Struct(fields.Length == 0 ? [m.UInt] : [.. fields.Select(f => f.Type.Id)]);
        return new(net, Shape.Struct, id, Math.Max(1, word), references ? 0 : layout.Size) { Fields = fields, HoldsReferences = references };
    }

    private static int Component(FieldInfo info) => info.Name switch { "X" => 0, "Y" => 1, "Z" => 2, "W" => 3, _ => throw new KernelException($"{info.Name} is not part of a vector") };

    private static int IndexOf(KernelType type, FieldInfo info)
    {
        if (type.Shape == Shape.Vector) return Component(info);
        for (int i = 0; i < type.Fields.Length; i++) if (type.Fields[i].Info.MetadataToken == info.MetadataToken) return i;
        throw new KernelException($"{type.Net.Name}.{info.Name} is not available inside the loop");
    }

    /// <summary>The places of all references inside a structure.</summary>
    private static IEnumerable<int[]> References(KernelType type)
    {
        for (int i = 0; i < type.Fields.Length; i++)
        {
            var field = type.Fields[i].Type;
            if (field.IsReference) yield return [i];
            else foreach (var inner in References(field)) yield return [i, .. inner];
        }
    }

    // ---------- Plain values ----------

    private static KernelValue Value(KernelType type, uint id) => new() { Place = Place.Value, Type = type, Id = id };
    private KernelValue Bool(uint truth) => new() { Place = Place.Value, Type = TypeOf(typeof(int)), Truth = truth };
    private KernelValue Number(int value) => new() { Place = Place.Value, Type = TypeOf(typeof(int)), Number = value, Id = _module.Constant(value) };
    private static KernelValue Local(KernelSlot slot) => new() { Place = Place.Local, Type = slot.Type, Slot = slot };
    private uint Add(uint value, int more) => more == 0 ? value : Emit(Op.IAdd, _module.UInt, value, _module.Constant(more));

    private uint Id(KernelValue value)
    {
        if (value.Place == Place.Null || value.Place == Place.Value && value.Type.IsReference) return Position(value);
        if (value.Place != Place.Value) throw new KernelException("a ref is used as a number");
        return value.Id != 0 ? value.Id : Emit(Op.Select, _module.UInt, value.Truth, _module.Constant(1u), _module.Constant(0u));
    }

    /// <summary>The value in the form that a variable or an array of the given type needs.</summary>
    private uint Fit(KernelValue value, KernelType type)
    {
        if (type.IsReference) Match(value, type);
        uint id = Id(value);
        if (value.Type.Id == type.Id || value.Type.IsReference) return id;
        if (value.Type.IsReal && type.IsReal) return Emit(Op.FConvert, type.Id, id);
        if (value.Type.Shape == Shape.Int && type.Shape == Shape.Long) return Emit(Op.SConvert, type.Id, id);
        if (value.Type.Shape == Shape.Long && type.Shape == Shape.Int) return Emit(Op.UConvert, type.Id, id);
        throw new KernelException($"{value.Type.Net.Name} is used as {type.Net.Name}");
    }

    private KernelValue Truthy(KernelValue value)
    {
        if (value.Place != Place.Value) return Number(value.Place == Place.Null ? 0 : 1);
        if (value.Number != null || value.Truth != 0) return value;
        if (value.Type.IsReference) return Present(value);
        return Bool(value.Type.IsReal ? Emit(Op.FUnordNotEqual, _module.Bool, value.Id, _module.Zero(value.Type.Id))
            : Emit(Op.INotEqual, _module.Bool, Hide(value.Id, value.Type.Shape == Shape.Long), _module.Zero(value.Type.Id)));
    }

    private uint Truth(KernelValue value)
    {
        value = Truthy(value);
        return value.Truth != 0 ? value.Truth : value.Number != 0 ? _module.True : _module.False;
    }

    private KernelValue Present(KernelValue value)
    {
        if (IsDescribed(value)) return Bool(Emit(Op.INotEqual, _module.Bool, Handle(value, KernelType.PresentWord), _module.Constant(0u)));
        return value.Id == 0 ? Number(1) : Bool(Emit(Op.INotEqual, _module.Bool, value.Id, _module.Constant(0u)));
    }

    /// <summary>The value leads to the description of an array. An array in a field for objects has a position like any other object.</summary>
    private static bool IsDescribed(KernelValue value) => value.Type.IsArray && (value.Origin != null || value.Id != 0);

    /// <summary>A description and an object cannot stand for each other while the loop runs.</summary>
    private static void Match(KernelValue value, KernelType type)
    {
        if (value.Place != Place.Null && IsDescribed(value) != type.IsArray) throw new KernelException($"{value.Type.Net.Name} is used as {type.Net.Name}");
    }

    private KernelValue Default(KernelType type)
    {
        if (type.IsReference) return new() { Place = Place.Null, Type = type };
        Dictionary<string, KernelValue>? parts = null;
        if (type.HoldsReferences)
            foreach (var path in References(type)) (parts ??= [])[string.Join('.', path)] = new() { Place = Place.Null, Type = TypeOf(typeof(object)) };
        return new() { Place = Place.Value, Type = type, Id = _module.Zero(type.Id), Number = type.Shape == Shape.Int ? 0 : null, Parts = parts };
    }

    /// <summary>A value that is fixed while the program runs.</summary>
    private KernelValue Constant(KernelType type, object? value)
    {
        var m = _module;
        // Reflection hands over the number itself, or nothing.
        if (Nullable.GetUnderlyingType(type.Net) != null)
            return Value(type, value == null ? m.Zero(type.Id) : m.Composite(type.Id, [m.Constant(1u), Constant(type.Fields[1].Type, value).Id]));
        if (value is Enum) value = System.Convert.ChangeType(value, Enum.GetUnderlyingType(value.GetType()));
        if (type.Shape == Shape.Int && value is not Half)
        {
            int number = value switch { bool b => b ? 1 : 0, char c => c, uint u => (int)u, _ => System.Convert.ToInt32(value) };
            return new() { Place = Place.Value, Type = type, Number = number, Id = m.Constant(number) };
        }
        return Value(type, value switch
        {
            Half half => m.Constant((uint)BitConverter.HalfToUInt16Bits(half)),
            float real => m.Constant(real),
            double real => m.Constant(real),
            Vector2 v => m.Composite(type.Id, [m.Constant(v.X), m.Constant(v.Y)]),
            Vector3 v => m.Composite(type.Id, [m.Constant(v.X), m.Constant(v.Y), m.Constant(v.Z)]),
            Vector4 v => m.Composite(type.Id, [m.Constant(v.X), m.Constant(v.Y), m.Constant(v.Z), m.Constant(v.W)]),
            ulong whole => m.Constant(whole),
            nuint whole => m.Constant((ulong)whole),
            nint whole => m.Constant((ulong)whole),
            long whole => m.Constant((ulong)whole),
            _ => type.Fields.Length == 0 ? m.Zero(type.Id) : m.Composite(type.Id, [.. type.Fields.Select(f => Constant(f.Type, f.Info.GetValue(value)).Id)])
        });
    }

    // ---------- Captured values ----------

    /// <summary>Give every record with a fixed place its position and complete the constants that refer to it.</summary>
    private int Settle()
    {
        int next = _classes.Values.Select(record => record.Words).Append(_blank).Max();
        Lay(_nothing);
        Lay(_root);
        Lay(_statics);
        if (next > CapturedWords) throw new KernelException("the loop uses too many captured values");
        foreach (var (at, record, word) in _later) _module.Set(at, (uint)(record.Position + word));
        return next;

        void Lay(KernelRecord record)
        {
            record.Position = next;
            record.Sample = null;
            next += record.Words;
            foreach (var child in record.Children) Lay(child);
        }
    }

    private uint PositionOf(KernelRecord record, int word)
    {
        if (_positions.TryGetValue((record, word), out uint id)) return id;
        id = _module.Later(out int at);
        _later.Add((at, record, word));
        return _positions[(record, word)] = id;
    }

    private uint Captured(uint position)
    {
        uint pointer = _module.Pointer(SpirvModule.StorageUniform, _module.UInt);
        return Emit(Op.Load, _module.UInt, Emit(Op.AccessChain, pointer, _captured, _module.Constant(0u), position));
    }

    /// <summary>Build a value from captured words.</summary>
    private uint Compose(KernelType type, Func<int, uint> word)
    {
        var m = _module;
        if (type.Id == m.Float) return Emit(Op.Bitcast, m.Float, word(0));
        if (type.Shape is Shape.Long or Shape.Double) return Emit(Op.Bitcast, type.Id, Emit(Op.CompositeConstruct, m.Vector(m.UInt, 2), word(0), word(1)));
        if (type.Shape != Shape.Vector) return word(0);
        var parts = new uint[type.Words];
        for (int i = 0; i < parts.Length; i++) parts[i] = Emit(Op.Bitcast, m.Float, word(i));
        return Emit(Op.CompositeConstruct, type.Id, parts);
    }

    /// <summary>Captured values with a fixed place are read once, before anything else.</summary>
    private uint Early(KernelRecord record, int word, KernelType type)
    {
        if (_earlyValues.TryGetValue((record, word, type.Id), out uint id)) return id;
        var code = _code;
        _code = _early;
        id = Compose(type, k => Captured(PositionOf(record, word + k)));
        _code = code;
        _sure.Add(id);
        return _earlyValues[(record, word, type.Id)] = id;
    }

    /// <summary>One word of the description of an array.</summary>
    private uint Handle(KernelValue array, int word) => HandleValue(array, word, TypeOf(typeof(uint)));
    private uint HandleAddress(KernelValue array, int word) => HandleValue(array, word, TypeOf(typeof(ulong)));

    private uint HandleValue(KernelValue array, int word, KernelType type)
    {
        if (array.Place == Place.Null) return _module.Zero(type.Id);
        if (!IsDescribed(array)) throw new KernelException(array.Type.IsArray ? $"{array.Type.Net.Name} is reached through another type" : $"{array.Type.Net.Name} is used as an array");
        return array.Id == 0 ? Early(array.Record!, array.Origin!.Word + word, type) : Compose(type, k => Captured(Add(array.Id, word + k)));
    }

    private uint Nothing() => Early(_nothing, 0, TypeOf(typeof(ulong)));

    /// <summary>The address of the first element, or of the place for its sums. An array that is empty or null has another place that can be
    /// used in spite of the error.</summary>
    private uint Start(KernelValue array, int word = 0)
    {
        uint address = HandleAddress(array, word);
        // Only what is chosen while the loop runs can be the null that stands at position zero.
        if (array.Place != Place.Null && array.Id == 0) return address;
        uint empty = Emit(Op.IEqual, _module.Bool, Handle(array, KernelType.LengthWord), _module.Constant(0u));
        return Emit(Op.Select, _module.ULong, empty, Nothing(), address);
    }

    /// <summary>The variable of a ref. It always leads to a place that can be used, also when an error comes before the first value.</summary>
    private KernelSlot RefSlot(string key)
    {
        var slot = NewSlot(TypeOf(typeof(ulong)), key);
        uint nothing = Nothing();
        SpirvModule.Word(_early, Op.Store, 3);
        _early.Add(slot.Id);
        _early.Add(nothing);
        return slot;
    }

    private static KernelRecord Child(KernelRecord record, FieldInfo[] path)
    {
        foreach (var child in record.Children) if (child.Path.AsSpan().SequenceEqual(path)) return child;
        object? sample = path.Length == 0 ? ((Delegate)record.Sample!).Target : record.Read(path);
        var added = new KernelRecord(sample?.GetType(), sample, record, path);
        if (sample is Delegate many && many.GetInvocationList().Length != 1) throw new KernelException("a delegate calls several methods");
        record.Children.Add(added);
        return added;
    }

    /// <summary>An object that is always reached the same way. Its class and methods are therefore known.</summary>
    private KernelValue Known(KernelRecord record, KernelType declared)
    {
        if (record.Sample == null) return new() { Place = Place.Null, Type = declared };
        if (record.Sample is ValueType) throw new KernelException($"{record.Type!.Name} is a structure that is used as an object");
        if (record.Sample is not Delegate method) return new() { Place = Place.Value, Type = TypeOf(record.Type!), Record = record };
        var target = method.Target == null ? null : Known(Child(record, []), TypeOf(typeof(object)));
        return new() { Place = Place.Value, Type = declared, Record = record, Method = record.Method, Target = target };
    }

    /// <summary>The fields that a kernel uses of all objects of one class and the classes derived from it.</summary>
    private KernelRecord ClassOf(Type type)
    {
        type = Family(type);
        if (type.IsInterface || type == typeof(object)) throw new KernelException("an object of an unknown class is used");
        return _classes.TryGetValue(type, out var known) ? known : _classes[type] = new(type, null, null, []) { Fixed = false };
    }

    internal static Type Family(Type type)
    {
        while (type.BaseType is { } parent && parent != typeof(object)) type = parent;
        return type;
    }

    /// <summary>The position of an object or array, for places where it is chosen while the loop runs.</summary>
    private uint Position(KernelValue value)
    {
        if (value.Place == Place.Null) return _module.Constant(0u);
        // Reading through the position does not show which array it was.
        if (value.Origin != null) value.Origin.Read = true;
        if (value.Id != 0) return value.Id;
        if (value.Origin != null) return PositionOf(value.Record!, value.Origin.Word);
        if (value.Method != null || value.Made != null) throw new KernelException("a lambda or an object made in the loop is chosen while the loop runs");
        if (value.Record!.Parent is not { } parent || value.Record.Path.Length == 0) throw new KernelException("the object that owns the loop is used as a value");
        var entry = parent.Use(value.Record.Path, TypeOf(value.Record.Path[^1].FieldType));
        return Early(parent, entry.Word, TypeOf(typeof(uint)));
    }

    private KernelValue LoadCaptured(KernelRecord record, uint position, FieldInfo[] path, KernelType type)
    {
        if (path.Length > 1 && TypeOf(path[^1].DeclaringType!) is { Shape: Shape.Vector } vector)
            return Value(type, Part(LoadCaptured(record, position, path[..^1], vector).Id, _module.Float, Component(path[^1])));
        if (type.Shape == Shape.Struct) return Build(type, (field, _) => LoadCaptured(record, position, [.. path, field.Info], field.Type));
        if (type.Shape == Shape.Object && record.Fixed) return Known(Child(record, path), type);
        var entry = record.Use(path, type);
        if (type.Shape is Shape.Array or Shape.Table or Shape.Scene)
            return record.Fixed ? new() { Place = Place.Value, Type = type, Record = record, Origin = entry }
                : new() { Place = Place.Value, Type = type, Id = Add(position, entry.Word), Origin = entry };
        return Value(type, record.Fixed ? Early(record, entry.Word, type) : Compose(type, k => Captured(Add(position, entry.Word + k))));
    }

    /// <summary>Read from an array whose elements lie among the captured values because they hold references.</summary>
    private KernelValue LoadListed(uint position, int offset, KernelType type) => type.Shape switch
    {
        Shape.Struct => Build(type, (field, _) => LoadListed(position, offset + field.Word, field.Type)),
        Shape.Array or Shape.Table or Shape.Scene => new() { Place = Place.Value, Type = type, Id = Add(position, offset) },
        _ => Value(type, Compose(type, k => Captured(Add(position, offset + k))))
    };

    /// <summary>Put a structure together. Known references stay beside it.</summary>
    private KernelValue Build(KernelType type, Func<KernelField, int, KernelValue> read)
    {
        if (type.Fields.Length == 0) return Value(type, _module.Zero(type.Id));
        var ids = new uint[type.Fields.Length];
        Dictionary<string, KernelValue>? parts = null;
        for (int i = 0; i < ids.Length; i++)
        {
            var part = read(type.Fields[i], i);
            if (part.IsKnown)
            {
                (parts ??= [])[$"{i}"] = part;
                ids[i] = _module.Constant(0u);
                continue;
            }
            ids[i] = Fit(part, type.Fields[i].Type);
            if (part.Parts != null) foreach (var (key, known) in part.Parts) (parts ??= [])[$"{i}.{key}"] = known;
        }
        return new() { Place = Place.Value, Type = type, Id = Emit(Op.CompositeConstruct, type.Id, ids), Parts = parts };
    }

    // ---------- Arrays ----------

    private uint Address(KernelValue at) => at.Offset == 0 ? at.Id : Emit(Op.IAdd, _module.ULong, at.Id, _module.Constant((ulong)at.Offset));

    private (uint Pointer, uint Stored, uint Align) Reach(uint address, int offset, KernelType type)
    {
        var m = _module;
        uint stored = type.Shape == Shape.Int ? type.Size switch { 1 => m.UByte, 2 => m.UShort, _ => m.UInt } : type.Shape == Shape.Double ? m.Float : type.Id;
        if (type.Shape == Shape.Double && _doubles) stored = m.Double;
        uint align = type.Shape == Shape.Vector ? 4 : (uint)type.Size;
        if (offset % align != 0) throw new KernelException("a structure is packed without its usual gaps");
        if (offset != 0) address = Emit(Op.IAdd, m.ULong, address, m.Constant((ulong)offset));
        return (Emit(Op.ConvertUToPtr, m.Pointer(SpirvModule.StorageAddress, stored), address), stored, align);
    }

    private uint LoadMemory(uint address, int offset, KernelType type)
    {
        if (type.Shape == Shape.Struct)
            return type.Fields.Length == 0 ? _module.Zero(type.Id)
                : Emit(Op.CompositeConstruct, type.Id, [.. type.Fields.Select(f => LoadMemory(address, offset + f.Offset, f.Type))]);
        if (type.Shape == Shape.Double && !_doubles) throw new KernelException("this graphics adapter cannot read arrays of double");
        var (pointer, stored, align) = Reach(address, offset, type);
        uint value = Emit(Op.Load, stored, pointer, 2, align);
        if (stored == type.Id) return value;
        bool signed = type.Net == typeof(sbyte) || type.Net == typeof(short) || type.Net.IsEnum && Enum.GetUnderlyingType(type.Net) is var kind &&
            (kind == typeof(sbyte) || kind == typeof(short));
        return Emit(signed ? Op.SConvert : Op.UConvert, type.Id, value);
    }

    private void StoreMemory(uint address, int offset, KernelType type, uint value)
    {
        if (type.Shape == Shape.Struct)
        {
            for (int i = 0; i < type.Fields.Length; i++)
                StoreMemory(address, offset + type.Fields[i].Offset, type.Fields[i].Type, Part(value, type.Fields[i].Type.Id, i));
            return;
        }
        if (type.Shape == Shape.Double && !_doubles) throw new KernelException("this graphics adapter cannot write arrays of double");
        var (pointer, stored, align) = Reach(address, offset, type);
        if (stored != type.Id) value = Emit(Op.UConvert, stored, value);
        Do(Op.Store, pointer, value, 2, align);
    }

    /// <summary>The length of an array or of one of its dimensions.</summary>
    private KernelValue Length(Frame frame, KernelValue array, int word = KernelType.LengthWord)
    {
        uint present = Handle(array, KernelType.PresentWord);
        if (_checked.Add(array.Id != 0 ? array.Id : present))
            Fail($"{Name(frame.Body.Method)} used an array that is null", Emit(Op.IEqual, _module.Bool, present, _module.Constant(0u)));
        return Value(TypeOf(typeof(int)), Handle(array, word));
    }

    private uint Index(Frame frame, KernelValue array, KernelValue index, int word = KernelType.LengthWord)
    {
        uint at = Id(index), length = Handle(array, word);
        bool wide = index.Type.Shape == Shape.Long;
        var m = _module;
        Fail($"{Name(frame.Body.Method)} used an index outside an array", Emit(Op.UGreaterThanEqual, m.Bool, at, wide ? Emit(Op.UConvert, m.ULong, length) : length));
        uint last = Emit(Op.ISub, m.UInt, Call(Glsl.UMax, m.UInt, length, m.Constant(1u)), m.Constant(1u));
        if (wide) at = Emit(Op.UConvert, m.UInt, at);
        // Not a choice between the index and 0 by the same condition: NVIDIA's driver 621.47 mixes up both when the index is a constant.
        return Call(Glsl.UMin, m.UInt, at, last);
    }

    private KernelType ElementOf(KernelType array) => TypeOf(array.Shape switch
    {
        Shape.Array => array.Net.GetElementType()!,
        Shape.Table => array.Net.GetGenericArguments()[0],
        _ => throw new KernelException("an array that is null is used")
    });

    private uint Offset(uint address, uint index, int size)
    {
        if (size != 1) index = Emit(Op.IMul, _module.UInt, index, _module.Constant(size));
        return Emit(Op.IAdd, _module.ULong, address, Emit(Op.UConvert, _module.ULong, index));
    }

    private KernelValue Element(Frame frame, KernelValue array, KernelValue index) => Element(array, Index(frame, array, index));

    /// <summary>An element of an array with several dimensions. The last one lies closest together.</summary>
    private KernelValue Element(Frame frame, KernelValue array, KernelValue[] indices)
    {
        uint at = 0;
        for (int i = 0; i < indices.Length; i++)
        {
            int word = KernelType.ArrayWords + i;
            uint index = Index(frame, array, indices[i], word);
            at = i == 0 ? index : Emit(Op.IAdd, _module.UInt, Emit(Op.IMul, _module.UInt, at, Handle(array, word)), index);
        }
        return Element(array, at);
    }

    private KernelValue Element(KernelValue array, uint at)
    {
        var element = ElementOf(array.Type);
        if (element.HoldsReferences)
            return new() { Place = Place.Captured, Type = element, Id = Emit(Op.IAdd, _module.UInt, Handle(array, 0), Emit(Op.IMul, _module.UInt, at, _module.Constant(element.Words))) };
        if (element.Size % element.Align != 0) throw new KernelException($"{element.Net.Name} is packed without its usual gaps");
        if (element.Size > GpuDevice.NothingSize) throw new KernelException($"{element.Net.Name} is too large");
        return new()
        {
            Place = Place.Memory, Type = element, Id = Offset(Start(array), at, element.Size), ReadOnly = array.Type.Shape == Shape.Array, Origin = array.Origin
        };
    }

    /// <summary>Add to an element that other elements of the loop may change at the same time. Real numbers are collected as whole
    /// numbers, so the result does not depend on the order.</summary>
    private void Sum(Frame frame, KernelValue array, KernelValue index, KernelValue value)
    {
        var m = _module;
        var element = ElementOf(array.Type);
        if (array.Origin == null) throw new KernelException("Gpu.Add needs a GpuArray that is always the same");
        bool real = element.Shape is Shape.Float or Shape.Vector;
        if (!real && element is not { Shape: Shape.Int, Size: 4 }) throw new KernelException($"Gpu.Add cannot add {element.Net.Name}");
        if (real) array.Origin.Summed = true;
        else array.Origin.Read = array.Origin.Written = true;
        uint address = Offset(Start(array, real ? KernelType.SumWord : 0), Index(frame, array, index), element.Size), id = Id(value);
        for (int i = 0; i < element.Words; i++)
        {
            uint part = !real ? id : element.Shape == Shape.Vector ? Part(id, m.Float, i) : id;
            if (real) part = Whole(Value(TypeOf(typeof(float)), Call(Glsl.RoundEven, m.Float, Emit(Op.FMul, m.Float, part, m.Constant(GpuTable.SumScale)))), true, 32);
            uint to = i == 0 ? address : Emit(Op.IAdd, m.ULong, address, m.Constant((ulong)(4 * i)));
            Emit(Op.AtomicIAdd, m.UInt, Emit(Op.ConvertUToPtr, m.Pointer(SpirvModule.StorageAddress, m.UInt), to), m.Constant(1u), m.Constant(0u), part);
        }
    }

    /// <summary>Keep the smaller or larger of a number and an element that others change at the same time. The bits of real numbers
    /// rise with positive numbers and fall with negative ones, so one whole step for each sign finds the same as a comparison.</summary>
    private void Limit(Frame frame, bool largest, KernelValue array, KernelValue index, KernelValue value)
    {
        var m = _module;
        var element = ElementOf(array.Type);
        uint address = Offset(Start(array), Index(frame, array, index), 4), scope = m.Constant(1u), none = m.Constant(0u);
        uint pointer = Emit(Op.ConvertUToPtr, m.Pointer(SpirvModule.StorageAddress, m.UInt), address), id = Id(value);
        if (array.Origin != null) array.Origin.Read = array.Origin.Written = true;
        else _writesAnything = true;
        if (element.Shape == Shape.Int)
        {
            Emit(element.Net == typeof(uint) ? largest ? Op.AtomicUMax : Op.AtomicUMin : largest ? Op.AtomicSMax : Op.AtomicSMin, m.UInt, pointer, scope, none, id);
            return;
        }
        uint bits = Emit(Op.Bitcast, m.UInt, id), negative = Emit(Op.INotEqual, m.Bool, Emit(Op.BitwiseAnd, m.UInt, bits, m.Constant(0x80000000u)), none);
        uint strange = Emit(Op.IsNan, m.Bool, id);
        // The step for the other sign, and both steps for NaN, get a number that changes nothing.
        uint idle = m.Constant(largest ? 0x80000000u : 0x7FFFFFFFu), rest = m.Constant(largest ? 0xFFFFFFFFu : 0u);
        uint above = Emit(Op.Select, m.UInt, Emit(Op.LogicalOr, m.Bool, negative, strange), idle, bits);
        uint below = Emit(Op.Select, m.UInt, Emit(Op.LogicalAnd, m.Bool, negative, Emit(Op.LogicalNot, m.Bool, strange)), bits, rest);
        Emit(largest ? Op.AtomicSMax : Op.AtomicSMin, m.UInt, pointer, scope, none, above);
        Emit(largest ? Op.AtomicUMin : Op.AtomicUMax, m.UInt, pointer, scope, none, below);
    }

    // ---------- Fields ----------

    private KernelValue Member(KernelValue owner, FieldInfo info)
    {
        var type = TypeOf(info.FieldType);
        switch (owner.Place)
        {
            case Place.Local:
                return new() { Place = Place.Local, Type = type, Slot = owner.Slot, Path = [.. owner.Path, IndexOf(owner.Type, info)] };
            case Place.Memory:
                int offset = owner.Type.Shape == Shape.Vector ? 4 * Component(info) : owner.Type.Fields[IndexOf(owner.Type, info)].Offset;
                return new() { Place = Place.Memory, Type = type, Id = owner.Id, Offset = owner.Offset + offset, ReadOnly = owner.ReadOnly, Origin = owner.Origin };
            case Place.Captured when owner.Record != null:
                return new() { Place = Place.Captured, Type = type, Record = owner.Record, Id = owner.Id, Fields = [.. owner.Fields, info] };
            case Place.Captured:
                int word = owner.Type.Shape == Shape.Vector ? Component(info) : owner.Type.Fields[IndexOf(owner.Type, info)].Word;
                return new() { Place = Place.Captured, Type = type, Id = owner.Id, Offset = owner.Offset + word };
            case Place.Value when owner.Made != null:
                return Local(owner.Made.Fields[info]);
            case Place.Value when owner.Type.Shape == Shape.Object && owner.Method == null:
                if (owner.Id == 0) return new() { Place = Place.Captured, Type = type, Record = owner.Record, Fields = [info] };
                if (_checked.Add(owner.Id))
                    Fail($"{info.DeclaringType?.Name}.{info.Name} was read from an object that is null", Emit(Op.IEqual, _module.Bool, owner.Id, _module.Constant(0u)));
                return new() { Place = Place.Captured, Type = type, Record = ClassOf(owner.Type.Net), Id = owner.Id, Fields = [info] };
            case Place.Null:
                throw new KernelException($"{info.DeclaringType?.Name}.{info.Name} is read from an object that is null");
            default:
                throw new KernelException($"{info.DeclaringType?.Name}.{info.Name} is not available inside the loop");
        }
    }

    private KernelValue Field(KernelValue owner, FieldInfo info)
    {
        if (owner.Place != Place.Value || owner.Type.Shape is not (Shape.Vector or Shape.Struct)) return Load(Member(owner, info));
        int index = IndexOf(owner.Type, info);
        if (owner.Type.Shape == Shape.Vector) return Value(TypeOf(typeof(float)), Part(owner.Id, _module.Float, index));
        var type = owner.Type.Fields[index].Type;
        if (owner.Parts != null && owner.Parts.TryGetValue($"{index}", out var known)) return known;
        return new() { Place = Place.Value, Type = type, Id = Part(owner.Id, type.Id, index), Parts = Inner(owner.Parts, $"{index}.") };
    }

    private static Dictionary<string, KernelValue>? Inner(Dictionary<string, KernelValue>? parts, string prefix)
    {
        if (parts == null) return null;
        var inner = parts.Where(p => p.Key.StartsWith(prefix, StringComparison.Ordinal)).ToDictionary(p => p.Key[prefix.Length..], p => p.Value);
        return inner.Count == 0 ? null : inner;
    }

    /// <summary>A static constructor of the program may contain loops, so it must not run while this thread holds the lock of all loops.</summary>
    private void Require(FieldInfo field)
    {
        var owner = field.DeclaringType!;
        if (!owner.Name.StartsWith('<') && owner.TypeInitializer != null && !_ready.Contains(owner)) throw new KernelStatics(owner);
    }

    private KernelValue Static(FieldInfo info)
    {
        Require(info);
        var type = TypeOf(info.FieldType);
        // The compiler fills its hidden lambda caches on first use. An empty one leads to the lambda itself.
        if (info.Name.StartsWith("<>9", StringComparison.Ordinal) && info.GetValue(null) == null) return new() { Place = Place.Null, Type = type };
        if (info.IsInitOnly && !type.HoldsReferences) return Constant(type, info.GetValue(null));
        return LoadCaptured(_statics, 0, [info], type);
    }

    // ---------- Reading and writing ----------

    private KernelValue Load(KernelValue at)
    {
        switch (at.Place)
        {
            case Place.Local:
                return LoadSlot(at);
            case Place.Memory:
                if (at.Origin != null) at.Origin.Read = true;
                return Value(at.Type, LoadMemory(at.Id, at.Offset, at.Type));
            case Place.Captured:
                return at.Record != null ? LoadCaptured(at.Record, at.Id, at.Fields, at.Type) : LoadListed(at.Id, at.Offset, at.Type);
            default:
                throw new KernelException("a ref is read before it is set");
        }
    }

    private void Store(KernelValue at, KernelValue value)
    {
        switch (at.Place)
        {
            case Place.Local:
                StoreSlot(at, value);
                break;
            case Place.Memory when at.ReadOnly:
                throw new KernelException("the loop writes to an ordinary array. Results need a GpuArray");
            case Place.Memory:
                if (at.Origin != null) at.Origin.Written = true;
                else _writesAnything = true;
                StoreMemory(at.Id, at.Offset, at.Type, Fit(value, at.Type));
                break;
            default:
                throw new KernelException(at.Fields.Length > 0 ? $"the loop changes {at.Fields[^1].Name}. Results need a GpuArray" : "the loop changes a captured value. Results need a GpuArray");
        }
    }

    private uint Pointer(KernelSlot slot, KernelType type, ReadOnlySpan<int> path)
    {
        if (path.Length == 0) return slot.Id;
        var operands = new uint[path.Length + 1];
        operands[0] = slot.Id;
        for (int i = 0; i < path.Length; i++) operands[i + 1] = _module.Constant(path[i]);
        return Emit(Op.AccessChain, _module.Pointer(SpirvModule.StorageFunction, type.Id), operands);
    }

    private KernelValue LoadSlot(KernelValue at)
    {
        var slot = at.Slot!;
        string key = at.PathKey;
        slot.Unread.Clear();
        if (at.Type.IsReference)
        {
            if (!_varying.Contains($"{slot.Key}:{key}"))
            {
                if (slot.Known.TryGetValue(key, out var known)) return known;
                _varying.Add($"{slot.Key}:{key}");
            }
            return new() { Place = Place.Value, Type = at.Type, Id = Emit(Op.Load, _module.UInt, Pointer(slot, at.Type, at.Path)) };
        }
        uint id = Emit(Op.Load, at.Type.Id, Pointer(slot, at.Type, at.Path));
        Note(id, slot.Id);
        if (!at.Type.HoldsReferences) return Value(at.Type, id);
        Dictionary<string, KernelValue>? parts = null;
        foreach (var path in References(at.Type))
        {
            string whole = string.Join('.', [.. at.Path, .. path]);
            if (!_varying.Contains($"{slot.Key}:{whole}") && slot.Known.TryGetValue(whole, out var known)) (parts ??= [])[string.Join('.', path)] = known;
        }
        return new() { Place = Place.Value, Type = at.Type, Id = id, Parts = parts };
    }

    private void StoreSlot(KernelValue at, KernelValue value)
    {
        var slot = at.Slot!;
        if (at.Type.IsReference)
        {
            StoreReference(slot, at.Type, at.Path, value);
            return;
        }
        Do(Op.Store, Pointer(slot, at.Type, at.Path), Fit(value, at.Type));
        if (value.Type.Shape != Shape.Double) Note(slot.Id, Key(value));
        if (!at.Type.HoldsReferences) return;
        foreach (var path in References(at.Type))
        {
            if (value.Parts != null && value.Parts.TryGetValue(string.Join('.', path), out var known)) StoreReference(slot, Inside(at.Type, path), [.. at.Path, .. path], known);
            else Vary(slot, string.Join('.', [.. at.Path, .. path]));
        }
    }

    private static KernelType Inside(KernelType type, int[] path)
    {
        foreach (int i in path) type = type.Fields[i].Type;
        return type;
    }

    private void StoreReference(KernelSlot slot, KernelType type, int[] path, KernelValue value)
    {
        string key = string.Join('.', path);
        if (value.IsKnown && !_varying.Contains($"{slot.Key}:{key}"))
        {
            bool isNew = slot.Known.TryAdd(key, value);
            // A new object starts with null in every field. Nobody sees it when the first value follows at once.
            if (!isNew && slot.Unread.Remove(key, out int run) && run == _run) slot.Known[key] = value;
            if (isNew && value.Place == Place.Null) slot.Unread[key] = _run;
            if (slot.Known[key].SameObject(value)) return;
        }
        Vary(slot, key);
        Match(value, type);
        Do(Op.Store, Pointer(slot, type, path), Position(value));
    }

    /// <summary>From now on the variable itself holds the position. If something already relied on one object, begin again.</summary>
    private void Vary(KernelSlot slot, string key)
    {
        if (_varying.Add($"{slot.Key}:{key}") && slot.Known.ContainsKey(key)) throw new KernelRetry();
    }

    private KernelValue Cast(KernelValue value, Type type, bool optional)
    {
        if (value.Place == Place.Null) return value;
        var actual = value.IsKnown && value.Origin == null && value.Method == null && value.Record?.Type != null ? value.Record.Type : value.Type.Net;
        if (type.IsAssignableFrom(actual)) return value;
        if (!value.IsKnown) throw new KernelException($"{actual.Name} is tested for {type.Name} while the loop runs");
        return optional ? new() { Place = Place.Null, Type = TypeOf(type) } : throw new KernelException($"{actual.Name} is not {type.Name}");
    }

    // ---------- Arithmetic ----------

    /// <summary>Bring both numbers to the wider type.</summary>
    private (uint A, uint B, KernelType Type) Pair(KernelValue a, KernelValue b, bool unsigned)
    {
        if (a.Place != Place.Value || b.Place != Place.Value) throw new KernelException("a ref is used in a calculation");
        if (a.Type.Shape == b.Type.Shape) return (Id(a), Id(b), a.Type);
        if (a.Type.IsReal && b.Type.IsReal)
        {
            var real = TypeOf(typeof(double));
            return (Fit(a, real), Fit(b, real), real);
        }
        var whole = TypeOf(typeof(long));
        return (Wide(a), Wide(b), whole);

        uint Wide(KernelValue value) => value.Type.Shape == Shape.Long ? Id(value) : value.Type.Shape == Shape.Int
            ? Emit(unsigned ? Op.UConvert : Op.SConvert, _module.ULong, Id(value)) : throw new KernelException("different kinds of numbers are combined");
    }

    private static readonly MethodInfo Remainder = ((Func<float, float, float>)KernelMath.Remainder).Method;
    private static readonly MethodInfo LongRemainder = ((Func<double, double, double>)KernelMath.Remainder).Method;

    private KernelValue Calculate(Frame frame, string name, KernelValue a, KernelValue b)
    {
        var m = _module;
        bool unsigned = name.EndsWith(".un", StringComparison.Ordinal);
        int dot = name.IndexOf('.');
        string op = dot < 0 ? name : name[..dot];
        if (a.Number is { } left && b.Number is { } right && Fold(op, left, right, unsigned) is { } known) return Number(known);
        if (op is "shl" or "shr")
        {
            uint number = Id(a), count = Id(b);
            var by = op == "shl" ? Op.ShiftLeftLogical : unsigned ? Op.ShiftRightLogical : Op.ShiftRightArithmetic;
            uint shifted = Emit(by, a.Type.Id, number, count);
            if (_intel && by != Op.ShiftRightArithmetic && a.Type.Shape == Shape.Int && a.Number == null) _shifts[shifted] = (number, op == "shl", b.Number);
            return Value(a.Type, shifted);
        }
        if (a.Truth != 0 && b.Truth != 0 && op is ("and" or "or" or "xor"))
            return From(Bool(Emit(op == "and" ? Op.LogicalAnd : op == "or" ? Op.LogicalOr : Op.LogicalNotEqual, m.Bool, a.Truth, b.Truth)), a, b);
        var (x, y, type) = Pair(a, b, unsigned);
        if (type.IsReal)
        {
            if (op == "rem") return Value(type, Inline(frame, type.Id == m.Float ? Remainder : LongRemainder, [Value(type, x), Value(type, y)])!.Id);
            if (op == "div") return Value(type, Divide(type.Id, x, y));
            var real = op switch { "add" => Op.FAdd, "sub" => Op.FSub, "mul" => Op.FMul, _ => throw new KernelException($"{op} on real numbers") };
            return Value(type, m.Exact(Emit(real, type.Id, x, y)));
        }
        if (op is "div" or "rem")
        {
            if (b.Number is null or 0 || b.Number == -1 && !unsigned)
            {
                bool wide = type.Shape == Shape.Long;
                uint wrong = Emit(Op.IEqual, m.Bool, y, m.Zero(type.Id));
                if (!unsigned)
                {
                    // The result has no place among the positive numbers.
                    uint smallest = Emit(Op.IEqual, m.Bool, x, wide ? m.Constant(1ul << 63) : m.Constant(int.MinValue));
                    uint turned = Emit(Op.IEqual, m.Bool, y, wide ? m.Constant(ulong.MaxValue) : m.Constant(-1));
                    wrong = Emit(Op.LogicalOr, m.Bool, wrong, Emit(Op.LogicalAnd, m.Bool, smallest, turned));
                }
                Fail($"{Name(frame.Body.Method)} divided by zero{(unsigned ? "" : " or the smallest number by -1")}", wrong);
                y = Emit(Op.Select, type.Id, wrong, wide ? m.Constant(1ul) : m.Constant(1u), y);
            }
            uint quotient = Emit(unsigned ? Op.UDiv : Op.SDiv, type.Id, x, y);
            if (op == "div") return Value(type, quotient);
            // Shaders leave the remainder of negative numbers open.
            return Value(type, unsigned ? Emit(Op.UMod, type.Id, x, y) : Emit(Op.ISub, type.Id, x, Emit(Op.IMul, type.Id, quotient, y)));
        }
        var whole = op switch
        {
            "add" => Op.IAdd, "sub" => Op.ISub, "mul" => Op.IMul, "and" => Op.BitwiseAnd, "or" => Op.BitwiseOr, "xor" => Op.BitwiseXor,
            _ => throw new KernelException($"{op} on whole numbers")
        };
        return From(Value(type, Emit(whole, type.Id, x, y)), a, b);
    }

    private static int? Fold(string op, int a, int b, bool unsigned) => unchecked(op switch
    {
        "add" => a + b,
        "sub" => a - b,
        "mul" => a * b,
        "and" => a & b,
        "or" => a | b,
        "xor" => a ^ b,
        "shl" => a << b,
        "shr" => unsigned ? (int)((uint)a >> b) : a >> b,
        "div" when b is not (0 or -1) => unsigned ? (int)((uint)a / (uint)b) : a / b,
        "rem" when b is not (0 or -1) => unsigned ? (int)((uint)a % (uint)b) : a % b,
        _ => null
    });

    /// <summary>The value is a number of the type double, which this adapter calculates as float, or depends on a comparison of such
    /// numbers.</summary>
    private bool IsLoose(KernelValue value)
    {
        if (_doubles) return false;
        var seen = new HashSet<uint>();
        var open = new Stack<uint>([Key(value)]);
        while (open.TryPop(out uint next))
        {
            if (next == uint.MaxValue) return true;
            if (seen.Add(next) && _origins.TryGetValue(next, out var origins)) foreach (uint origin in origins) open.Push(origin);
        }
        return false;
    }

    private static uint Key(KernelValue value) => value.Type.Shape == Shape.Double ? uint.MaxValue : value.Truth != 0 ? value.Truth : value.Id;

    private void Note(uint result, uint origin)
    {
        if (_doubles) return;
        if (!_origins.TryGetValue(result, out var origins)) _origins[result] = origins = [];
        origins.Add(origin);
    }

    private KernelValue From(KernelValue result, KernelValue a, KernelValue b)
    {
        Note(Key(result), Key(a));
        Note(Key(result), Key(b));
        return result;
    }

    /// <summary>A whole number that decides which way to go. Where three ways part by the lowest bit of a chosen number, such as
    /// Math.Max(i, 3) &amp; 1, Intel's driver 32.0.101.8826 takes the wrong one. It does so because it knows that the bit is 0 or 1. A zero that it
    /// does not know hides this.</summary>
    private uint Hide(uint number, bool isLong)
    {
        if (!_intel) return number;
        return isLong ? Emit(Op.BitwiseXor, _module.ULong, number, Emit(Op.UConvert, _module.ULong, _zero)) : Emit(Op.BitwiseXor, _module.UInt, number, _zero);
    }

    private KernelValue Compare(string op, KernelValue a, KernelValue b)
    {
        var m = _module;
        if (a.Place != Place.Value || b.Place != Place.Value || a.Type.IsReference || b.Type.IsReference)
        {
            if (a.Place == Place.Value && b.Place == Place.Value && (a.Type.Net == typeof(string) || b.Type.Net == typeof(string)))
                throw new KernelException("two texts are compared as objects");
            return CompareReferences(op == "eq", a, b);
        }
        if (a.Number is { } left && b.Number is { } right)
            return Number((op switch
            {
                "eq" => left == right,
                "ne.un" => left != right,
                "gt" => left > right,
                "ge" => left >= right,
                "lt" => left < right,
                "le" => left <= right,
                "gt.un" => (uint)left > (uint)right,
                "ge.un" => (uint)left >= (uint)right,
                "lt.un" => (uint)left < (uint)right,
                _ => (uint)left <= (uint)right
            }) ? 1 : 0);
        if (a.Truth != 0 && b.Number == 0 && op is "eq") return From(Bool(Emit(Op.LogicalNot, m.Bool, a.Truth)), a, b);
        if (a.Truth != 0 && b.Number == 0 && op is ("ne.un" or "gt.un")) return a;
        if (a.Truth != 0 && b.Truth != 0 && op is "eq") return From(Bool(Emit(Op.LogicalEqual, m.Bool, a.Truth, b.Truth)), a, b);
        var (x, y, type) = Pair(a, b, op.EndsWith(".un", StringComparison.Ordinal));
        if (op is "eq" or "ne.un" && !type.IsReal) x = Hide(x, type.Shape == Shape.Long);
        var by = type.IsReal
            ? op switch
            {
                "eq" => Op.FOrdEqual, "ne.un" => Op.FUnordNotEqual, "gt" => Op.FOrdGreaterThan, "gt.un" => Op.FUnordGreaterThan,
                "ge" => Op.FOrdGreaterThanEqual, "ge.un" => Op.FUnordGreaterThanEqual, "lt" => Op.FOrdLessThan, "lt.un" => Op.FUnordLessThan,
                "le" => Op.FOrdLessThanEqual, _ => Op.FUnordLessThanEqual
            }
            : op switch
            {
                "eq" => Op.IEqual, "ne.un" => Op.INotEqual, "gt" => Op.SGreaterThan, "gt.un" => Op.UGreaterThan, "ge" => Op.SGreaterThanEqual,
                "ge.un" => Op.UGreaterThanEqual, "lt" => Op.SLessThan, "lt.un" => Op.ULessThan, "le" => Op.SLessThanEqual, _ => Op.ULessThanEqual
            };
        return From(Bool(Emit(by, m.Bool, x, y)), a, b);
    }

    private KernelValue CompareReferences(bool equal, KernelValue a, KernelValue b)
    {
        if (a.Place == Place.Null || b.Place == Place.Null)
        {
            var present = Truthy(a.Place == Place.Null ? b : a);
            if (!equal) return present;
            return present.Number is { } known ? Number(known == 0 ? 1 : 0) : Bool(Emit(Op.LogicalNot, _module.Bool, present.Truth));
        }
        if (a.SameObject(b)) return Number(equal ? 1 : 0);
        if (a.Type.IsArray && b.Type.Shape == a.Type.Shape)
        {
            // Every array has its own place in memory.
            uint place = Emit(Op.IEqual, _module.Bool, HandleAddress(a, 0), HandleAddress(b, 0));
            uint present = Emit(Op.IEqual, _module.Bool, Handle(a, KernelType.PresentWord), Handle(b, KernelType.PresentWord));
            uint same = Emit(Op.LogicalAnd, _module.Bool, place, present);
            return Bool(equal ? same : Emit(Op.LogicalNot, _module.Bool, same));
        }
        if (a.Type.Shape != Shape.Object || b.Type.Shape != Shape.Object) throw new KernelException("two refs are compared");
        return Bool(Emit(equal ? Op.IEqual : Op.INotEqual, _module.Bool, Position(a), Position(b)));
    }

    /// <summary>.NET limits numbers that are too large and turns NaN into zero. Shaders leave both open.</summary>
    /// <param name="size">The size of the whole number in bits.</param>
    private uint Whole(KernelValue value, bool signed, int size)
    {
        var m = _module;
        bool wide = size == 64;
        uint id = Id(value), type = value.Type.Id, whole = wide ? m.ULong : m.UInt;
        int bits = size - (signed ? 1 : 0);
        // The first number that is too large, and the last one before it that both kinds of numbers have.
        double end = Math.ScaleB(1, bits), low = signed ? -end : 0;
        double high = type == m.Float ? MathF.BitDecrement((float)end) : wide ? Math.BitDecrement(end) : end - 1;
        // Not FClamp: NVIDIA compares only the upper half of a double with a constant there.
        uint limited = Emit(Op.Select, type, Emit(Op.FOrdLessThan, m.Bool, id, Real(low)), Real(low), id);
        limited = Emit(Op.Select, type, Emit(Op.FOrdGreaterThan, m.Bool, limited, Real(high)), Real(high), limited);
        uint number = Emit(signed ? Op.ConvertFToS : Op.ConvertFToU, whole, limited);
        ulong most = ulong.MaxValue >> 64 - bits;
        number = Emit(Op.Select, whole, Emit(Op.FOrdGreaterThanEqual, m.Bool, id, Real(end)), wide ? m.Constant(most) : m.Constant((uint)most), number);
        return Emit(Op.Select, whole, Emit(Op.IsNan, m.Bool, id), m.Zero(whole), number);

        uint Real(double number) => type == m.Float ? m.Constant((float)number) : m.Constant(number);
    }

    private KernelValue Convert(string name, KernelValue value)
    {
        var m = _module;
        bool unsigned = name.EndsWith(".un", StringComparison.Ordinal);
        string to = name.Replace("ovf.", "", StringComparison.Ordinal);
        if (to != "r.un") to = to.Replace(".un", "", StringComparison.Ordinal);
        if (value.Place != Place.Value || value.Type.IsReference) throw new KernelException("a ref is converted to a number");
        var shape = value.Type.Shape;
        // An index of 64 bits is checked again when it is used.
        if (name.StartsWith("ovf.", StringComparison.Ordinal) && !(shape == Shape.Long && to is "i" or "u")) throw new KernelException("the loop uses checked arithmetic");
        var number = TypeOf(typeof(int));
        switch (to)
        {
            case "i4" or "u4":
                if (shape == Shape.Int) return value;
                return Value(number, shape == Shape.Long ? Emit(Op.UConvert, m.UInt, Id(value)) : Whole(value, to == "i4", 32));
            case "i1" or "u1" or "i2" or "u2":
                if (value.Number is { } known) return Number(to switch { "i1" => (sbyte)known, "u1" => (byte)known, "i2" => (short)known, _ => (ushort)known });
                if (value.Truth != 0) return value;
                if (value.Type.IsReal) return Value(number, Whole(value, to[0] == 'i', 8 * (to[1] - '0')));
                uint id = Id(Convert("i4", value)), shift = m.Constant(to[1] == '1' ? 24u : 16u);
                return Value(number, to[0] == 'u' ? Emit(Op.BitwiseAnd, m.UInt, id, m.Constant(to == "u1" ? 255u : 65535u))
                    : Emit(Op.ShiftRightArithmetic, m.UInt, Emit(Op.ShiftLeftLogical, m.UInt, id, shift), shift));
            case "i8" or "u8" or "i" or "u":
                if (shape == Shape.Long) return value;
                bool signed = to[0] == 'i';
                return Value(TypeOf(typeof(long)), shape == Shape.Int ? Emit(signed ? Op.SConvert : Op.UConvert, m.ULong, Id(value)) : Whole(value, signed, 64));
            case "r4" or "r8" or "r.un":
                var real = TypeOf(to == "r4" ? typeof(float) : typeof(double));
                if (value.Type.IsReal) return Value(real, Fit(value, real));
                return Value(real, Emit(unsigned ? Op.ConvertUToF : Op.ConvertSToF, real.Id, Id(value)));
            default:
                throw new KernelException($"a conversion to {to}");
        }
    }
}
