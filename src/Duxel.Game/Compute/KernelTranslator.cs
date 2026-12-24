using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.InteropServices;

namespace Duxel.Game;

/// <summary>A finished shader and what it needs from the captured values.</summary>
internal sealed record KernelShader(byte[] Code, KernelRecord Root, KernelRecord Statics, KernelRecord[] Classes, string[] Sites,
    int Words, int Nothing, bool WritesAnything);

/// <summary>Translate the body of a C# loop into a compute shader. Every called method becomes part of the shader.
/// Captured values are read from a block that is written before each run.</summary>
internal sealed partial class KernelTranslator
{
    internal const int CapturedWords = 16384;
    private const int LargestDepth = 60, LargestCode = 3_000_000;

    private sealed class Frame(KernelBody body, KernelValue[] arguments, Frame? caller, string key)
    {
        public readonly KernelBody Body = body;
        public readonly KernelValue[] Arguments = arguments;
        public readonly Frame? Caller = caller;
        public readonly string Key = key;
        public readonly int Depth = caller == null ? 0 : caller.Depth + 1;
        /// <summary>Variables, values that are still valid in the current block, and refs to other places.</summary>
        public readonly KernelSlot?[] Slots = new KernelSlot?[body.Locals.Length];
        public readonly KernelValue?[] Current = new KernelValue?[body.Locals.Length];
        /// <summary>The same for arguments that the method changes.</summary>
        public readonly KernelValue?[] Changed = new KernelValue?[arguments.Length];
        public readonly Merge?[] Refs = new Merge?[body.Locals.Length];
        public readonly FlowLabel Exit = new();
        public readonly Merge Result = new(key + ">");
        public KernelValue? Direct;
        public int At;
    }

    /// <summary>A value that several paths deliver.</summary>
    private sealed class Merge(string key)
    {
        public readonly string Key = key;
        public KernelSlot? Slot;
        public KernelValue? Shape;
        /// <summary>Instructions that are already translated rely on the shape.</summary>
        public bool Taken;
    }

    private sealed class BlockState
    {
        public readonly FlowBlock Flow = new();
        public bool Reached;
        public List<KernelValue>? Values;
        public List<Merge>? Merges;
        /// <summary>What the locals hold at the end, and the comparison there.</summary>
        public KernelValue?[] Locals = [];
        public (KernelValue Left, KernelValue Right, string Name)? Compared;
        /// <summary>The values that decide which block comes next.</summary>
        public KernelValue[] Tests = [];
    }

    private readonly SpirvModule _module;
    private readonly bool _doubles, _intel;
    /// <summary>What answers, whole numbers and variables were made from. Only for adapters without double, see IsLoose.</summary>
    private readonly Dictionary<uint, List<uint>> _origins = [];
    /// <summary>References that change while the loop runs, found by an earlier attempt.</summary>
    private readonly HashSet<string> _varying;
    private readonly Dictionary<MethodBase, KernelBody> _bodies;
    /// <summary>Classes whose static constructor has run.</summary>
    private readonly HashSet<Type> _ready;
    private readonly Dictionary<Type, KernelType> _types = [];
    private readonly Dictionary<Type, KernelRecord> _classes = [];
    /// <summary>Variables and what they hold at first. Zero for the state of a ray, which has no such value.</summary>
    private readonly List<(uint Type, uint Id, uint First)> _variables = [];
    private readonly Dictionary<uint, uint> _pointers = [];
    private readonly KernelFolder _folder;
    private readonly List<string> _sites = [];
    private readonly KernelRecord _root, _statics = new(null, null, null, []) { Statics = true };
    /// <summary>The address of memory that belongs to no array.</summary>
    private readonly KernelRecord _nothing = new(null, null, null, []) { Words = 2 };
    /// <summary>The captured values begin with this many zeros. The position zero stands for null, so an object that is null has
    /// nothing but zeros and empty arrays.</summary>
    private int _blank = 1;
    private readonly uint _captured, _error;
    /// <summary>Always zero, but the shader compiler cannot know it.</summary>
    private uint _zero;
    /// <summary>Numbers that are right in spite of an error.</summary>
    private readonly HashSet<uint> _sure = [];
    /// <summary>Shifts that may be half of a rotation. Only for Intel.</summary>
    private readonly Dictionary<uint, (uint Number, bool Left, int? Count)> _shifts = [];
    private List<uint> _code = [];
    private List<FlowNode> _nodes = [];
    private bool _writesAnything;
    private int _size;
    /// <summary>The number of the current run of instructions. Nothing branches within one.</summary>
    private int _run;
    /// <summary>The current run of instructions may find an error.</summary>
    private bool _fails;

    private KernelTranslator(object? target, bool doubles, bool rays, bool intel, HashSet<Type> ready, HashSet<string> varying, Dictionary<MethodBase, KernelBody> bodies)
    {
        _bodies = bodies;
        _ready = ready;
        _doubles = doubles;
        _rays = rays;
        _intel = intel;
        _varying = varying;
        _module = new(doubles);
        _captured = _module.UniformWords(CapturedWords);
        _error = _module.PrivateWord();
        _folder = new(_module, _pointers);
        _root = new(target?.GetType(), target, null, []);
    }

    /// <summary>The shader for one delegate that receives the element's index, or its column and row.</summary>
    /// <exception cref="KernelStatics">A static constructor has to run first.</exception>
    internal static KernelShader Translate(Delegate body, bool flat, bool doubles, bool rays, bool intel, HashSet<Type> ready)
    {
        var varying = new HashSet<string>();
        var bodies = new Dictionary<MethodBase, KernelBody>();
        while (true)
        {
            int before = varying.Count;
            try
            {
                return new KernelTranslator(body.Target, doubles, rays, intel, ready, varying, bodies).Build(body, flat);
            }
            catch (KernelRetry) when (varying.Count > before)
            {
            }
            catch (Exception error) when (error is not (KernelException or KernelRetry or KernelStatics or OutOfMemoryException))
            {
                // Unusual code must not stop a program that also runs without an adapter.
                throw new KernelException("the loop uses code that is not known for shaders", error);
            }
        }
    }

    private KernelShader Build(Delegate body, bool flat)
    {
        var m = _module;
        uint input = m.GlobalInvocation();
        // First column and row, the end of both, then the address where errors are reported.
        uint pushed = m.PushBlock([m.UInt, m.UInt, m.UInt, m.UInt, m.ULong], [0, 4, 8, 12, 16]);

        var kind = TypeOf(typeof(int));
        uint id = Emit(Op.Load, m.Vector(m.UInt, 3), input);
        uint column = Emit(Op.IAdd, m.UInt, Part(id, m.UInt, 0), Push(0)), row = Emit(Op.IAdd, m.UInt, Part(id, m.UInt, 1), Push(1));
        _zero = Emit(Op.ShiftRightLogical, m.UInt, column, m.Constant(31u));
        uint outside = Emit(Op.UGreaterThanEqual, m.Bool, column, Push(2));
        if (!flat) outside = Emit(Op.LogicalOr, m.Bool, outside, Emit(Op.UGreaterThanEqual, m.Bool, row, Push(3)));
        Do(Op.Store, _error, m.Constant(0u));
        var arguments = new List<KernelValue>();
        if (body.Target != null) arguments.Add(Known(_root, TypeOf(body.Target.GetType())));
        arguments.Add(Value(kind, column));
        if (!flat) arguments.Add(Value(kind, row));
        _sure.UnionWith([column, row]);
        var frame = Open(null, body.Method, [.. arguments], "");
        var start = Flush();
        var main = Translate(frame);

        uint finish = m.Id(), entry = m.Id();
        var words = new List<uint>();
        var writer = new KernelWriter(m, words, finish, _error, _zero);
        writer.Write(new FlowList([.. start, new FlowIf(outside, new FlowReturn(), main)]));
        words = HideSigns(words);
        var variables = _variables.Where(v => v.First != 0).Select(v => (v.Id, v.First)).ToList();
        if (writer.Pending != 0) variables.Add((writer.Pending, 0));
        var tidy = new KernelTidy(m, [.. _early, .. words], variables);
        words = tidy.Run();
        m.Forget(tidy.Gone);

        int total = Settle();
        _code = [];
        Do(Op.Function, m.Void, entry, 0, m.Function(m.Void));
        Do(Op.Label, m.Id());
        if (writer.Pending != 0) _variables.Add((m.Pointer(SpirvModule.StorageFunction, m.UInt), writer.Pending, 0));
        foreach (var (type, variable, first) in _variables)
            if (tidy.Gone.Contains(variable)) continue;
            else if (first == 0) Do(Op.Variable, type, variable, SpirvModule.StorageFunction);
            else Do(Op.Variable, type, variable, SpirvModule.StorageFunction, first);
        _code.AddRange(words);
        Do(Op.FunctionEnd);

        // Report the first error of this element after its work.
        Do(Op.Function, m.Void, finish, 0, m.Function(m.Void));
        Do(Op.Label, m.Id());
        uint error = Emit(Op.Load, m.UInt, _error);
        uint report = m.Id(), done = m.Id(), failed = Emit(Op.INotEqual, m.Bool, error, m.Constant(0u));
        Do(Op.SelectionMerge, done, 0);
        Do(Op.BranchConditional, failed, report, done);
        Do(Op.Label, report);
        uint address = Emit(Op.Load, m.ULong, Emit(Op.AccessChain, m.Pointer(SpirvModule.StoragePush, m.ULong), pushed, m.Constant(4u)));
        uint status = Emit(Op.ConvertUToPtr, m.Pointer(SpirvModule.StorageAddress, m.UInt), address);
        Emit(Op.AtomicCompareExchange, m.UInt, status, m.Constant(1u), m.Constant(0u), m.Constant(0u), error, m.Constant(0u));
        Do(Op.Branch, done);
        Do(Op.Label, done);
        Do(Op.Return);
        Do(Op.FunctionEnd);
        var code = m.Build(entry, _code, flat ? 64u : 8u, flat ? 1u : 8u);
        return new(code, _root, _statics, [.. _classes.Values], [.. _sites], total, _nothing.Position, _writesAnything);

        uint Push(uint member) => Emit(Op.Load, m.UInt, Emit(Op.AccessChain, m.Pointer(SpirvModule.StoragePush, m.UInt), pushed, m.Constant(member)));
    }

    // ---------- Emitting ----------

    private uint Emit(Op op, uint type, params ReadOnlySpan<uint> operands)
    {
        uint id = _module.Id();
        SpirvModule.Word(_code, op, operands.Length + 3);
        _code.Add(type);
        _code.Add(id);
        _code.AddRange(operands);
        return id;
    }

    private void Do(Op op, params ReadOnlySpan<uint> operands)
    {
        SpirvModule.Word(_code, op, operands.Length + 1);
        _code.AddRange(operands);
    }

    private uint Call(Glsl function, uint type, params ReadOnlySpan<uint> operands)
    {
        uint id = _module.Id();
        SpirvModule.Word(_code, Op.ExtInst, operands.Length + 5);
        _code.Add(type);
        _code.Add(id);
        _code.Add(_module.Extended);
        _code.Add((uint)function);
        _code.AddRange(operands);
        return id;
    }

    private uint Part(uint composite, uint type, int index) => Emit(Op.CompositeExtract, type, composite, (uint)index);

    /// <summary>End the current run of instructions and return everything collected for this block.</summary>
    private List<FlowNode> Flush()
    {
        if (_code.Count > 0) _nodes.Add(new FlowCode(_code, _fails));
        _fails = false;
        _size += _code.Count;
        if (_size > LargestCode) throw new KernelException("the loop is too long");
        _run++;
        _checked.Clear();
        var nodes = _nodes;
        (_code, _nodes) = ([], []);
        return nodes;
    }

    private KernelSlot NewSlot(KernelType type, string key)
    {
        uint id = _module.Id(), pointer = _module.Pointer(SpirvModule.StorageFunction, type.Id);
        _variables.Add((pointer, id, _module.Zero(type.Id)));
        _pointers[id] = pointer;
        return new(type, id, key);
    }

    /// <summary>Run instructions only if a condition holds. The result is false otherwise.</summary>
    private uint When(uint condition, string key, Func<uint> truth)
    {
        var m = _module;
        var slot = NewSlot(TypeOf(typeof(int)), key);
        Do(Op.Store, slot.Id, m.Constant(0u));
        var nodes = Flush();
        Do(Op.Store, slot.Id, Emit(Op.Select, m.UInt, truth(), m.Constant(1u), m.Constant(0u)));
        nodes.Add(new FlowIf(condition, new FlowList(Flush()), new FlowList([])));
        _nodes = nodes;
        return Emit(Op.INotEqual, m.Bool, Emit(Op.Load, m.UInt, slot.Id), m.Constant(0u));
    }

    // ---------- Methods ----------

    /// <summary>The name in the source. A lambda goes by the method that contains it.</summary>
    internal static string Name(MethodBase method)
    {
        var type = method.DeclaringType;
        while (type is { DeclaringType: { } outer } && type.Name.StartsWith('<')) type = outer;
        string name = method.Name, shorter = name.TrimStart('<');
        int end = shorter.IndexOf('>');
        return $"{type?.Name}.{(shorter.Length < name.Length && end > 0 ? shorter[..end] : name)}";
    }

    private static Type ReturnType(MethodBase method) => (method as MethodInfo)?.ReturnType ?? typeof(void);

    /// <summary>Prepare a call. Parameters that the method changes get a variable of their own.</summary>
    private Frame Open(Frame? caller, MethodBase method, KernelValue[] arguments, string key)
    {
        if (!_bodies.TryGetValue(method, out var body)) _bodies[method] = body = new(method);
        var parameters = method.GetParameters();
        int first = method.IsStatic ? 0 : 1;
        var frame = new Frame(body, arguments, caller, key);
        for (int i = 0; i < arguments.Length; i++)
        {
            if (!body.ArgumentWritten[i]) continue;
            var type = i < first ? method.DeclaringType! : parameters[i - first].ParameterType;
            if (type.IsByRef || i < first) throw new KernelException($"{Name(method)} replaces a ref parameter");
            var slot = NewSlot(TypeOf(type), $"{key}a{i}");
            Store(Local(slot), arguments[i]);
            if (!body.ArgumentAddressed[i]) frame.Changed[i] = arguments[i];
            arguments[i] = Local(slot);
        }
        return frame;
    }

    private static bool IsLibrary(MethodBase method) => method.Module.Assembly.GetName().Name is { } name && name.StartsWith("System.", StringComparison.Ordinal);

    private KernelValue? Inline(Frame caller, MethodBase method, KernelValue[] arguments)
    {
        if (!IsLibrary(method) || IsLibrary(caller.Body.Method)) return Insert(caller, method, arguments);
        try
        {
            return Insert(caller, method, arguments);
        }
        catch (Exception error) when (error is not (KernelRetry or KernelStatics or OutOfMemoryException))
        {
            // Name the call in the source, not what stops it deep inside .NET.
            throw new KernelException($"{Name(method)} is not available inside the loop", error);
        }
    }

    private KernelValue? Insert(Frame caller, MethodBase method, KernelValue[] arguments)
    {
        if (caller.Depth > LargestDepth) throw new KernelException($"{Name(method)} is called too deeply");
        for (var at = caller; at != null; at = at.Caller)
            if (at.Body.Method == method) throw new KernelException($"{Name(method)} calls itself");
        var frame = Open(caller, method, arguments, $"{caller.Key}/{caller.At}");
        if (frame.Body.IsMissing) throw new KernelException($"{Name(method)} is not available inside the loop");
        if (frame.Body.Blocks.Length == 1)
        {
            Run(frame, frame.Body.Blocks[0], new BlockState(), null);
            return frame.Direct;
        }
        var nodes = Flush();
        var inner = Translate(frame);
        nodes.Add(new FlowRegion(frame.Exit, inner));
        _nodes = nodes;
        return frame.Result.Shape == null ? null : Take(frame.Result);
    }

    private FlowNode Translate(Frame frame)
    {
        var body = frame.Body;
        var states = new BlockState[body.Blocks.Length];
        for (int i = 0; i < states.Length; i++) states[i] = new();
        states[0].Reached = true;
        foreach (int index in body.Graph.Sequence)
        {
            var state = states[index];
            if (!state.Reached) continue;
            Run(frame, body.Blocks[index], state, states);
            state.Flow.Code = new FlowList([state.Flow.Code, .. Flush()]);
            state.Locals = [.. frame.Current];
            if (body.IsHead(index)) state.Flow.Turns = TurnsOf(frame, index, states);
        }
        // A tolerance that is too small for float would never be reached.
        if (body.Blocks.Any(head => body.IsHead(head.Index) && body.Exits(head.Index).Where(end => states[end].Reached).ToArray() is { Length: > 0 } ends && ends.All(end => states[end].Tests.Any(IsLoose))))
            throw new KernelException($"{Name(body.Method)} ends a loop by comparing double values, which this adapter calculates as float");
        _folder.Fold(states[0].Flow);
        return KernelFlow.Build(states[0].Flow, Vary);
    }

    private bool IsSure(KernelValue? value) => value != null && (value.Number != null || value.Id != 0 && _sure.Contains(value.Id));

    private KernelValue Follow(KernelValue result, params ReadOnlySpan<KernelValue> from)
    {
        foreach (var value in from) if (!IsSure(value)) return result;
        if (result.Id != 0) _sure.Add(result.Id);
        return result;
    }

    /// <summary>What an error can do to the number of turns of a loop.</summary>
    private Turns TurnsOf(Frame frame, int head, BlockState[] states)
    {
        const int Many = 100_000;
        var graph = frame.Body.Graph;
        if (frame.Body.Counter(head, a => frame.Arguments[a] is { Place: Place.Value, Made: null }) is not var (local, grows)) return Turns.Open;
        if (states[head].Compared is not var (left, right, name)) return Turns.Open;
        var counter = frame.Current[local];
        if (left != counter && right != counter) return Turns.Open;
        var limit = left == counter ? right : left;
        bool less = name[1] == 'l', unsigned = name.Contains(".un"), stays = graph.Loops[frame.Body.Blocks[head].Next[0].Index].Contains(head);
        // It has to move towards the limit, and there has to be a number behind that.
        if ((less == stays) == (left == counter) != grows) return Turns.Open;
        bool inclusive = name[2] == 'e' == stays;
        if (inclusive && limit.Number == (unsigned ? grows ? -1 : 0 : grows ? int.MaxValue : int.MinValue)) return Turns.Open;
        // The limit, and what the counter starts from
        var ends = new List<KernelValue?> { limit };
        ends.AddRange(graph.Before[head].Where(b => !graph.Loops[b].Contains(head)).Select(b => states[b].Locals.ElementAtOrDefault(local)));
        // A loop that can also end elsewhere may count on that, so its limit has to be known and near.
        bool searches = frame.Body.Exits(head).Any(end => end != head);
        foreach (var end in ends)
            if (end?.Number is { } number ? (unsigned ? (uint)number : Math.Abs((long)number)) > Many : searches) return Turns.Open;
        return ends.All(IsSure) ? Turns.Sure : Turns.Set;
    }

    /// <summary>Intel's driver 32.0.101.8826 makes one instruction of the two halves of a rotation, which loses the sign of a negated number.
    /// Adding a zero that it does not know hides the sign. Right behind a sum this takes no time, because both become one instruction.</summary>
    private List<uint> HideSigns(List<uint> words)
    {
        var kinds = _shifts.Values.Select(shift => (shift.Left, shift.Count)).ToHashSet();
        var halves = _shifts.Where(one => kinds.Any(other => other.Left != one.Value.Left &&
            (other.Count == null || one.Value.Count == null || (other.Count + one.Value.Count) % 32 == 0))).ToDictionary(one => one.Key, one => one.Value.Number);
        if (halves.Count == 0) return words;
        var numbers = halves.Values.ToHashSet();
        var hidden = new HashSet<uint>();
        bool ready = false;
        _code = new(words.Count * 5 / 4);
        for (int i = 0; i < words.Count; i += (int)(words[i] >> 16))
        {
            var one = CollectionsMarshal.AsSpan(words).Slice(i, (int)(words[i] >> 16));
            var op = (Op)(ushort)one[0];
            if (ready && op is Op.IAdd or Op.ISub or Op.BitwiseXor && numbers.Contains(one[2]))
            {
                hidden.Add(one[2]);
                Do(op == Op.BitwiseXor ? op : Op.IAdd, one[1], one[2], Emit(op, one[1], one[3], one[4]), _zero);
            }
            else if (op is Op.ShiftLeftLogical or Op.ShiftRightLogical && halves.TryGetValue(one[2], out uint number) && !hidden.Contains(number))
                Do(op, one[1], one[2], Emit(Op.IAdd, one[1], number, _zero), one[4]);
            else _code.AddRange(one);
            ready |= one.Length > 2 && one[2] == _zero;
        }
        return _code;
    }

    /// <summary>Let the way out of a loop depend on the element. Elements run in groups, and Intel's compiler sends a group that
    /// leaves the loop early through the exit that belongs to a condition shared by all elements.</summary>
    private uint Vary(FlowBlock block)
    {
        uint chosen = Emit(Op.Select, _module.UInt, block.Condition, _module.Constant(1u), _module.Constant(0u));
        uint condition = Emit(Op.INotEqual, _module.Bool, Emit(Op.IAdd, _module.UInt, chosen, _zero), _module.Constant(0u));
        block.Code = new FlowList([block.Code, .. Flush()]);
        return condition;
    }

    /// <summary>Hand the evaluation stack to the next block.</summary>
    private void Enter(Frame frame, IlBlock from, IlBlock to, BlockState[] states, List<KernelValue> stack)
    {
        var state = states[to.Index];
        var graph = frame.Body.Graph;
        if (graph.Before[to.Index].Count == 1 && graph.Loops[from.Index].IsSubsetOf(graph.Loops[to.Index])) state.Values = [.. stack];
        else if (stack.Count > 0)
        {
            state.Merges ??= [.. stack.Select((_, i) => new Merge($"{frame.Key}b{to.Index}.{i}"))];
            if (state.Merges.Count != stack.Count) throw new KernelException($"{Name(frame.Body.Method)} leaves an uneven stack");
            for (int i = 0; i < stack.Count; i++) Put(state.Merges[i], stack[i]);
        }
        state.Reached = true;
    }

    private void Put(Merge merge, KernelValue value)
    {
        var shape = merge.Shape;
        if (value.Place is Place.Local or Place.Method or Place.Captured)
        {
            if (shape != null && !(shape.Place == value.Place && shape.Type == value.Type && shape.Slot == value.Slot && shape.Method == value.Method &&
                shape.Id == 0 == (value.Id == 0) && shape.Record == value.Record && shape.Offset == value.Offset && shape.Path.AsSpan().SequenceEqual(value.Path) &&
                shape.Fields.AsSpan().SequenceEqual(value.Fields))) throw new KernelException("a ref chooses between different variables");
            merge.Shape = value;
            if (value.Id == 0) return;
            // The position may differ between the paths.
            merge.Slot ??= NewSlot(TypeOf(typeof(uint)), merge.Key);
            Do(Op.Store, merge.Slot.Id, value.Id);
        }
        else if (value.Place == Place.Memory)
        {
            if (shape != null && (shape.Place != Place.Memory || shape.Type != value.Type))
                throw new KernelException("a ref chooses between different kinds of data");
            if (shape != null && (shape.Origin != value.Origin || shape.ReadOnly != value.ReadOnly))
            {
                // Reading through the ref does not show which of the arrays it was.
                if (shape.Origin != null) shape.Origin.Read = true;
                if (value.Origin != null) value.Origin.Read = true;
                if (merge.Taken && shape.ReadOnly != value.ReadOnly) throw new KernelException("a ref moves between an ordinary array and a GpuArray");
                // The instructions so far took the first array for the only one, and may have changed it.
                _writesAnything |= merge.Taken;
            }
            merge.Slot ??= RefSlot(merge.Key);
            Do(Op.Store, merge.Slot.Id, Address(value));
            merge.Shape = new()
            {
                Place = Place.Memory, Type = value.Type, ReadOnly = value.ReadOnly || shape?.ReadOnly == true,
                Origin = shape == null || shape.Origin == value.Origin ? value.Origin : null
            };
        }
        else
        {
            merge.Slot ??= NewSlot(value.Type, merge.Key);
            // Null may have come first and says nothing about the type.
            Store(value.Type.IsReference ? new() { Place = Place.Local, Type = value.Type, Slot = merge.Slot } : Local(merge.Slot), value);
            if (shape == null || shape.Place == Place.Null) merge.Shape = new() { Place = value.Place, Type = value.Type };
            else if (value.Place != Place.Null && value.Type.IsReference && value.Type != shape.Type)
            {
                if (merge.Taken) throw new KernelException("a variable changes to an object of another class");
                merge.Shape = new() { Place = Place.Value, Type = Common(shape.Type, value.Type) };
            }
        }
    }

    /// <summary>What is still known about an object that belongs to one of two classes.</summary>
    private KernelType Common(KernelType a, KernelType b)
    {
        if (a.Shape != Shape.Object || b.Shape != Shape.Object) throw new KernelException("arrays of different types are chosen while the loop runs");
        var type = a.Net;
        while (!type.IsAssignableFrom(b.Net)) type = type.BaseType ?? typeof(object);
        return TypeOf(type);
    }

    private KernelValue Take(Merge merge)
    {
        var shape = merge.Shape!;
        merge.Taken = true;
        if (merge.Slot == null) return shape;
        if (shape.Place == Place.Captured)
            return new() { Place = Place.Captured, Type = shape.Type, Record = shape.Record, Fields = shape.Fields, Offset = shape.Offset, Id = Emit(Op.Load, _module.UInt, merge.Slot.Id) };
        if (shape.Place == Place.Memory)
            return new() { Place = Place.Memory, Type = shape.Type, ReadOnly = shape.ReadOnly, Origin = shape.Origin, Id = Emit(Op.Load, _module.ULong, merge.Slot.Id) };
        return Load(new() { Place = Place.Local, Type = shape.Type, Slot = merge.Slot });
    }

    // ---------- Locals ----------

    private KernelSlot Slot(Frame frame, int index) =>
        frame.Slots[index] ??= NewSlot(TypeOf(frame.Body.Locals[index]), $"{frame.Key}l{index}");

    private KernelValue LoadLocal(Frame frame, int index)
    {
        if (frame.Current[index] is { } value) return value;
        if (frame.Body.Locals[index].IsByRef)
            return Take(frame.Refs[index] ?? throw new KernelException($"{Name(frame.Body.Method)} uses a ref before it is set"));
        value = Load(Local(Slot(frame, index)));
        if (!frame.Body.Addressed[index]) frame.Current[index] = value;
        return value;
    }

    private void StoreLocal(Frame frame, int index, KernelValue value)
    {
        var body = frame.Body;
        if (body.Locals[index].IsByRef)
        {
            frame.Current[index] = value;
            if (body.Crossing[index]) Put(frame.Refs[index] ??= new($"{frame.Key}r{index}"), value);
            return;
        }
        if (body.Addressed[index])
        {
            Store(Local(Slot(frame, index)), value);
            return;
        }
        frame.Current[index] = value;
        if (body.Crossing[index]) Store(Local(Slot(frame, index)), value);
    }

    // ---------- Instructions ----------

    /// <summary>The compiler keeps the delegates of nested lambdas and of methods in hidden fields.</summary>
    private static bool IsCache(FieldInfo field) => field.Name.StartsWith("<>9", StringComparison.Ordinal) || field.DeclaringType?.Name == "<>O";

    private void Run(Frame frame, IlBlock block, BlockState state, BlockState[]? states)
    {
        if (block.Fails)
        {
            Fail($"{Name(frame.Body.Method)} {frame.Body.Message(block)}");
            Leave(frame, state, null);
            return;
        }
        Array.Clear(frame.Current);
        if (block.Index > 0 || frame.Body.IsHead(0)) Array.Clear(frame.Changed);
        var stack = new List<KernelValue>();
        if (state.Values != null) stack.AddRange(state.Values);
        else if (state.Merges != null) foreach (var merge in state.Merges) stack.Add(Take(merge));
        var code = frame.Body.Code;
        Type? constrained = null;
        for (int i = block.Start; i < block.End; i++)
        {
            var il = code[i];
            string name = il.Code.Name!;
            frame.At = il.Offset;
            switch (name)
            {
                case "nop" or "break" or "readonly." or "volatile." or "unaligned." or "tail.":
                    break;
                case "constrained.":
                    constrained = (Type)il.Operand!;
                    break;
                case "ldarg.0" or "ldarg.1" or "ldarg.2" or "ldarg.3":
                    Argument(name[^1] - '0');
                    break;
                case "ldarg.s" or "ldarg":
                    Argument(il.Number);
                    break;
                case "ldarga.s" or "ldarga":
                    stack.Add(frame.Arguments[il.Number]);
                    break;
                case "starg.s" or "starg":
                    var change = Pop();
                    Store(frame.Arguments[il.Number], change);
                    if (!frame.Body.ArgumentAddressed[il.Number]) frame.Changed[il.Number] = change;
                    break;
                case "ldloc.0" or "ldloc.1" or "ldloc.2" or "ldloc.3":
                    stack.Add(LoadLocal(frame, name[^1] - '0'));
                    break;
                case "ldloc.s" or "ldloc":
                    stack.Add(LoadLocal(frame, il.Number));
                    break;
                case "ldloca.s" or "ldloca":
                    stack.Add(Local(Slot(frame, il.Number)));
                    break;
                case "stloc.0" or "stloc.1" or "stloc.2" or "stloc.3":
                    StoreLocal(frame, name[^1] - '0', Pop());
                    break;
                case "stloc.s" or "stloc":
                    StoreLocal(frame, il.Number, Pop());
                    break;
                case "ldc.i4.m1":
                    stack.Add(Number(-1));
                    break;
                case "ldc.i4.0" or "ldc.i4.1" or "ldc.i4.2" or "ldc.i4.3" or "ldc.i4.4" or "ldc.i4.5" or "ldc.i4.6" or "ldc.i4.7" or "ldc.i4.8":
                    stack.Add(Number(name[^1] - '0'));
                    break;
                case "ldc.i4.s" or "ldc.i4":
                    stack.Add(Number(il.Number));
                    break;
                case "ldc.i8":
                    stack.Add(Value(TypeOf(typeof(long)), _module.Constant((ulong)(long)il.Operand!)));
                    break;
                case "ldc.r4":
                    stack.Add(Value(TypeOf(typeof(float)), _module.Constant((float)il.Operand!)));
                    break;
                case "ldc.r8":
                    stack.Add(Value(TypeOf(typeof(double)), _module.Constant((double)il.Operand!)));
                    break;
                case "ldnull":
                    stack.Add(new() { Place = Place.Null, Type = TypeOf(typeof(object)) });
                    break;
                case "dup":
                    stack.Add(stack[^1]);
                    break;
                case "pop":
                    Pop();
                    break;
                case "add" or "sub" or "mul" or "div" or "div.un" or "rem" or "rem.un" or "and" or "or" or "xor" or "shl" or "shr" or "shr.un":
                    var right = Pop();
                    var left = Pop();
                    var answer = Calculate(frame, name, left, right);
                    // A division by zero is an error, and its answer stands for nothing.
                    bool divides = !left.Type.IsReal && name is "div" or "div.un" or "rem" or "rem.un";
                    stack.Add(divides && right.Number is null or 0 or -1 ? answer : Follow(answer, left, right));
                    break;
                case "neg":
                    var positive = Pop();
                    stack.Add(positive.Number is { } number ? Number(-number)
                        : Follow(Value(positive.Type, Emit(positive.Type.IsReal ? Op.FNegate : Op.SNegate, positive.Type.Id, Id(positive))), positive));
                    break;
                case "not":
                    var bits = Pop();
                    stack.Add(bits.Number is { } plain ? Number(~plain) : Value(bits.Type, Emit(Op.Not, bits.Type.Id, Id(bits))));
                    break;
                case "ceq" or "cgt" or "cgt.un" or "clt" or "clt.un":
                    var second = Pop();
                    stack.Add(Compare(name[1..], Pop(), second));
                    break;
                case "br" or "br.s":
                    Continue(block.Next[0]);
                    return;
                case "brtrue" or "brtrue.s" or "brfalse" or "brfalse.s":
                    state.Tests = [Pop()];
                    Choose(Truthy(state.Tests[0]), name[2] == 't');
                    return;
                case "beq" or "beq.s" or "bne.un" or "bne.un.s" or "bge" or "bge.s" or "bge.un" or "bge.un.s" or "bgt" or "bgt.s" or "bgt.un"
                    or "bgt.un.s" or "ble" or "ble.s" or "ble.un" or "ble.un.s" or "blt" or "blt.s" or "blt.un" or "blt.un.s":
                    var b = Pop();
                    var a = Pop();
                    if (name is not ("beq" or "beq.s" or "bne.un" or "bne.un.s")) state.Compared = (a, b, name);
                    state.Tests = [a, b];
                    Choose(Compare(name[1..].Replace(".s", ""), a, b), true);
                    return;
                case "switch":
                    Select(Pop());
                    return;
                case "ret":
                    Leave(frame, state, ReturnType(frame.Body.Method) == typeof(void) ? null : Pop());
                    return;
                case "ldfld":
                    stack.Add(Field(Pop(), (FieldInfo)il.Operand!));
                    break;
                case "ldflda":
                    stack.Add(Member(Pop(), (FieldInfo)il.Operand!));
                    break;
                case "stfld":
                    var stored = Pop();
                    var owner = Pop();
                    if (!IsCache((FieldInfo)il.Operand!)) Store(Member(owner, (FieldInfo)il.Operand!), stored);
                    break;
                case "ldsfld":
                    stack.Add(Static((FieldInfo)il.Operand!));
                    break;
                case "ldsflda":
                    Require((FieldInfo)il.Operand!);
                    stack.Add(new() { Place = Place.Captured, Type = TypeOf(((FieldInfo)il.Operand!).FieldType), Record = _statics, Fields = [(FieldInfo)il.Operand!] });
                    break;
                case "stsfld":
                    if (!IsCache((FieldInfo)il.Operand!)) throw new KernelException($"it changes the static field {((FieldInfo)il.Operand!).Name}");
                    Pop();
                    break;
                case "ldlen":
                    stack.Add(Length(frame, Pop()));
                    break;
                case "ldelema":
                    var position = Pop();
                    stack.Add(Element(frame, Pop(), position));
                    break;
                case "ldelem.i1" or "ldelem.u1" or "ldelem.i2" or "ldelem.u2" or "ldelem.i4" or "ldelem.u4" or "ldelem.i8" or "ldelem.i"
                    or "ldelem.r4" or "ldelem.r8" or "ldelem.ref" or "ldelem":
                    var at = Pop();
                    stack.Add(Load(Element(frame, Pop(), at)));
                    break;
                case "stelem.i1" or "stelem.i2" or "stelem.i4" or "stelem.i8" or "stelem.i" or "stelem.r4" or "stelem.r8" or "stelem.ref" or "stelem":
                    var entry = Pop();
                    var place = Pop();
                    Store(Element(frame, Pop(), place), entry);
                    break;
                case "ldobj" or "ldind.i1" or "ldind.u1" or "ldind.i2" or "ldind.u2" or "ldind.i4" or "ldind.u4" or "ldind.i8" or "ldind.i"
                    or "ldind.r4" or "ldind.r8" or "ldind.ref":
                    stack.Add(Load(Pop()));
                    break;
                case "stobj" or "stind.i1" or "stind.i2" or "stind.i4" or "stind.i8" or "stind.i" or "stind.r4" or "stind.r8" or "stind.ref":
                    var written = Pop();
                    Store(Pop(), written);
                    break;
                case "initobj":
                    var target = Pop();
                    Store(target, Default(target.Type));
                    break;
                case "sizeof":
                    stack.Add(Number(ManagedLayout.Of((Type)il.Operand!).Size));
                    break;
                case "castclass" or "isinst":
                    stack.Add(Cast(Pop(), (Type)il.Operand!, name == "isinst"));
                    break;
                case "ldftn":
                    stack.Add(new() { Place = Place.Method, Type = TypeOf(typeof(object)), Method = (MethodBase)il.Operand! });
                    break;
                case "newobj":
                    var constructor = (ConstructorInfo)il.Operand!;
                    stack.Add(Create(frame, constructor, PopArguments(constructor.GetParameters().Length)));
                    break;
                case "call" or "callvirt":
                    var method = (MethodBase)il.Operand!;
                    var arguments = PopArguments(method.GetParameters().Length + (method.IsStatic ? 0 : 1));
                    var result = Invoke(frame, method, arguments, constrained, name == "callvirt");
                    constrained = null;
                    if (ReturnType(method) != typeof(void)) stack.Add(result!);
                    break;
                default:
                    if (name.StartsWith("conv.", StringComparison.Ordinal))
                    {
                        // An unsigned number on its way to a float does not need the step through a double.
                        bool shorter = name == "conv.r.un" && i + 1 < block.End && code[i + 1].Code.Name == "conv.r4";
                        var converted = Pop();
                        stack.Add(Follow(Convert(shorter ? "r4.un" : name[5..], converted), converted));
                        break;
                    }
                    throw new KernelException(name switch
                    {
                        "box" or "unbox" or "unbox.any" => $"{Name(frame.Body.Method)} uses a value as an object",
                        "newarr" or "localloc" => $"{Name(frame.Body.Method)} creates an array inside the loop",
                        "ldstr" => $"{Name(frame.Body.Method)} uses text",
                        "add.ovf" or "add.ovf.un" or "sub.ovf" or "sub.ovf.un" or "mul.ovf" or "mul.ovf.un" => $"{Name(frame.Body.Method)} uses checked arithmetic",
                        _ => $"{Name(frame.Body.Method)} uses {name}"
                    });
            }
        }
        Continue(block.Next[0]);

        KernelValue Pop()
        {
            var value = stack[^1];
            stack.RemoveAt(stack.Count - 1);
            return value;
        }

        KernelValue[] PopArguments(int count)
        {
            var list = stack.GetRange(stack.Count - count, count).ToArray();
            stack.RemoveRange(stack.Count - count, count);
            return list;
        }

        void Argument(int index)
        {
            var value = frame.Arguments[index];
            if (frame.Body.ArgumentWritten[index])
            {
                value = frame.Changed[index] ?? Load(value);
                if (!frame.Body.ArgumentAddressed[index]) frame.Changed[index] = value;
            }
            stack.Add(value);
        }

        void Continue(IlBlock next)
        {
            Enter(frame, block, next, states!, stack);
            state.Flow.First = states![next.Index].Flow;
        }

        void Choose(KernelValue condition, bool wanted)
        {
            var (yes, no) = wanted ? (block.Next[0], block.Next[1]) : (block.Next[1], block.Next[0]);
            if (condition.Number is { } known || yes == no)
            {
                Continue(condition.Number is 0 ? no : yes);
                return;
            }
            state.Flow.Condition = Truth(condition);
            Enter(frame, block, yes, states!, stack);
            Enter(frame, block, no, states!, stack);
            (state.Flow.First, state.Flow.Second) = (states![yes.Index].Flow, states[no.Index].Flow);
        }

        void Select(KernelValue value)
        {
            var next = block.Next;
            if (value.Number is { } known)
            {
                Continue(known >= 0 && known < next.Length - 1 ? next[known] : next[^1]);
                return;
            }
            // One comparison per case. The last target is the default.
            uint id = Hide(Id(value), false);
            var loops = frame.Body.Graph.Loops;
            // When all targets that remain lie outside a loop, the comparison stands behind that loop and cannot use a number from inside.
            int near = 1;
            while (near < next.Length - 1 && loops[block.Index].All(head => next.Skip(near).Any(n => loops[n.Index].Contains(head)))) near++;
            var slot = near < next.Length - 1 ? NewSlot(TypeOf(typeof(int)), $"{frame.Key}s{block.Index}") : null;
            if (slot != null) Do(Op.Store, slot.Id, id);
            foreach (var to in next.Distinct()) Enter(frame, block, to, states!, stack);
            var flow = state.Flow;
            for (int i = 0; i < next.Length - 1; i++)
            {
                if (i >= near)
                {
                    state.Flow.Code = new FlowList([state.Flow.Code, .. Flush()]);
                    id = Emit(Op.Load, _module.UInt, slot!.Id);
                }
                flow.Condition = Emit(Op.IEqual, _module.Bool, id, _module.Constant(i));
                if (i >= near) flow.Code = new FlowList(Flush());
                flow.First = states![next[i].Index].Flow;
                flow.Second = i == next.Length - 2 ? states[next[^1].Index].Flow : new FlowBlock();
                flow = flow.Second;
            }
        }
    }

    private void Leave(Frame frame, BlockState state, KernelValue? value)
    {
        var type = ReturnType(frame.Body.Method);
        // After an error any value will do, so that the rest can finish. A ref keeps the place that it had before.
        if (value == null && type != typeof(void) && frame.Caller != null && !type.IsByRef) value = Default(TypeOf(type));
        if (value != null)
        {
            if (frame.Body.Blocks.Length == 1) frame.Direct = value;
            else Put(frame.Result, value);
        }
        if (frame.Caller != null) state.Flow.Leave = frame.Exit;
    }

    /// <summary>Remember the first error of this element. It goes on with other values, but its loops end.</summary>
    private void Fail(string text, uint? condition = null)
    {
        int site = _sites.IndexOf(text) + 1;
        if (site == 0)
        {
            _sites.Add(text);
            site = _sites.Count;
        }
        uint old = Emit(Op.Load, _module.UInt, _error);
        uint fresh = Emit(Op.IEqual, _module.Bool, old, _module.Constant(0u));
        if (condition is { } wrong) fresh = Emit(Op.LogicalAnd, _module.Bool, fresh, wrong);
        Do(Op.Store, _error, Emit(Op.Select, _module.UInt, fresh, _module.Constant(site), old));
        _fails = true;
    }
}
