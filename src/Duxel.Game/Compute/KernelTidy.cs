using System.Runtime.InteropServices;

namespace Duxel.Game;

/// <summary>Turns short choices into calculations without a branch. The methods that a loop calls become part of its shader wherever they are
/// called, and drivers take minutes for the thousands of branches that their small choices would leave there.</summary>
/// <param name="variables">The type of the pointer to each variable.</param>
internal sealed class KernelFolder(SpirvModule module, Dictionary<uint, uint> variables)
{
    /// <summary>The adapter calculates both sides of such a choice. Together they must not take longer than a branch.</summary>
    private const int Most = 16;

    private readonly Dictionary<FlowBlock, int> _before = [];
    private readonly HashSet<FlowBlock> _gone = [];
    /// <summary>The types of pointers to parts of variables.</summary>
    private readonly Dictionary<uint, uint> _parts = [];

    public void Fold(FlowBlock entry)
    {
        _before.Clear();
        _gone.Clear();
        // Inner choices come first.
        var order = new List<FlowBlock>();
        var stack = new Stack<(FlowBlock Block, bool Done)>([(entry, false)]);
        _before[entry] = 1;
        while (stack.TryPop(out var at))
        {
            if (at.Done)
            {
                order.Add(at.Block);
                continue;
            }
            stack.Push((at.Block, true));
            foreach (var next in KernelFlow.Next(at.Block))
                if (!_before.TryAdd(next, 1)) _before[next]++;
                else stack.Push((next, false));
        }
        foreach (var block in order)
            while (!_gone.Contains(block) && Shorten(block)) { }
    }

    private bool Shorten(FlowBlock block)
    {
        if (block.First is not { } first) return false;
        if (block.Second is not { } second || second == first)
        {
            if (first == block || _before[first] > 1) return false;
            Append(block, first.Code);
            (block.Condition, block.First, block.Second, block.Leave) = (first.Condition, first.First, first.Second, first.Leave);
            _gone.Add(first);
            return true;
        }
        uint condition = block.Condition;
        var then = new List<uint>();
        var other = new List<uint>();
        int cost = 0;
        if (IsSide(first) && IsSide(second) && first.First == second.First && first.Leave == second.Leave)
        {
            if (!Read(first.Code, null, then, ref cost) || !Read(second.Code, null, other, ref cost)) return false;
            Append(block, new FlowCode([.. Guard(then, condition, true), .. Guard(other, condition, false)], false));
            Leave(first, first.First);
            _gone.Add(second);
            block.Leave = first.Leave;
            return true;
        }
        if (IsSide(first) && first.First == second && Read(first.Code, null, then, ref cost))
        {
            Append(block, new FlowCode(Guard(then, condition, true), false));
            Leave(first, second);
            return true;
        }
        cost = 0;
        if (IsSide(second) && second.First == first && Read(second.Code, null, other, ref cost))
        {
            Append(block, new FlowCode(Guard(other, condition, false), false));
            Leave(second, first);
            return true;
        }
        return Join(first, second, true) || Join(second, first, false);

        bool IsSide(FlowBlock side) => side != block && _before[side] == 1 && (side.Second == null || side.Second == side.First);

        void Leave(FlowBlock side, FlowBlock? next)
        {
            _gone.Add(side);
            (block.Condition, block.First, block.Second) = (0, next, null);
            if (next != null) _before[next]--;
        }

        // Two choices in a row that share a destination are one with a longer condition.
        bool Join(FlowBlock inner, FlowBlock shared, bool wanted)
        {
            if (inner == block || _before[inner] > 1 || inner.First == null || inner.Second == null || inner.First == inner.Second) return false;
            if (inner.First != shared && inner.Second != shared) return false;
            var code = new List<uint>();
            int length = 0;
            if (!Read(inner.Code, null, code, ref length)) return false;
            code = Guard(code, condition, wanted);
            uint answer = inner.Condition;
            // With a wanted condition both have to hold for the other destination. Otherwise one of them is enough for the shared one.
            if (inner.First == shared == wanted) answer = Add(code, Op.LogicalNot, answer);
            block.Condition = wanted ? Add(code, Op.LogicalAnd, condition, answer) : Add(code, Op.LogicalOr, condition, answer);
            var last = inner.First == shared ? inner.Second : inner.First;
            (block.First, block.Second) = wanted ? (last, shared) : (shared, last);
            Append(block, new FlowCode(code, false));
            _before[shared]--;
            _gone.Add(inner);
            return true;
        }
    }

    private static void Append(FlowBlock block, FlowNode code)
    {
        if (block.Code is not FlowList list) block.Code = list = new([block.Code]);
        if (code is FlowList more) list.Items.AddRange(more.Items);
        else list.Items.Add(code);
    }

    private uint Add(List<uint> code, Op op, params ReadOnlySpan<uint> operands)
    {
        uint id = module.Id();
        SpirvModule.Word(code, op, operands.Length + 3);
        code.Add(module.Bool);
        code.Add(id);
        code.AddRange(operands);
        return id;
    }

    /// <summary>The instructions, if they are nothing but a short calculation that can do no harm when its result is not wanted.</summary>
    private bool Read(FlowNode node, FlowLabel? end, List<uint> to, ref int cost)
    {
        switch (node)
        {
            case FlowCode { Fails: false } code:
                foreach (var one in new Instructions(code.Words))
                {
                    cost += Cost(one);
                    if (cost > Most) return false;
                }
                to.AddRange(code.Words);
                return true;
            case FlowList list:
                foreach (var item in list.Items) if (!Read(item, end, to, ref cost)) return false;
                return true;
            case FlowRegion region:
                return Read(region.Body, region.End, to, ref cost);
            case FlowJump jump:
                return jump.To == end;
            default:
                return false;
        }
    }

    private int Cost(ReadOnlySpan<uint> one)
    {
        const int Never = 1000;
        switch ((Op)(ushort)one[0])
        {
            case Op.Load:
                // What is read from an array has an alignment too, and its address may be wrong.
                return one.Length > 4 ? Never : 0;
            case Op.AccessChain:
                foreach (uint index in one[4..]) if (!module.IsConstant(index)) return Never;
                _parts[one[2]] = one[1];
                return 0;
            case Op.Store:
                return one.Length == 3 && PointerOf(one[1]) is var pointer and not 0 && module.IsPlain(module.Target(pointer)) ? 1 : Never;
            case Op.CompositeConstruct or Op.CompositeExtract or Op.CompositeInsert or Op.VectorShuffle or Op.Bitcast:
                return 0;
            case Op.UConvert or Op.SConvert or Op.FConvert or Op.ConvertFToS or Op.ConvertFToU or Op.ConvertSToF or Op.ConvertUToF
                or Op.SNegate or Op.FNegate or Op.IAdd or Op.ISub or Op.IMul or Op.FAdd or Op.FSub or Op.FMul or Op.Not or Op.BitwiseAnd or Op.BitwiseOr
                or Op.BitwiseXor or Op.ShiftLeftLogical or Op.ShiftRightLogical or Op.ShiftRightArithmetic or Op.BitCount or Op.Select or Op.Any or Op.All
                or Op.IsNan or (>= Op.LogicalEqual and <= Op.FUnordGreaterThanEqual):
                return 1;
            case Op.VectorTimesScalar or Op.Dot or Op.UMulExtended:
                return 2;
            case Op.FDiv:
                return 4;
            case Op.ExtInst:
                return (Glsl)one[4] switch
                {
                    Glsl.Sqrt => 4,
                    Glsl.PackHalf2x16 or Glsl.UnpackHalf2x16 or Glsl.FMix => 2,
                    Glsl.Exp or Glsl.Log or Glsl.Exp2 or Glsl.Log2 => Never,
                    <= Glsl.Fract or (>= Glsl.FMin and <= Glsl.SClamp) or Glsl.Fma or Glsl.FindILsb or Glsl.FindUMsb => 1,
                    _ => Never
                };
            default:
                return Never;
        }
    }

    private uint PointerOf(uint id) => variables.TryGetValue(id, out uint type) || _parts.TryGetValue(id, out type) ? type : 0;

    /// <summary>The same instructions, but variables only change when the condition has the wanted value.</summary>
    private List<uint> Guard(List<uint> code, uint condition, bool wanted)
    {
        var to = new List<uint>(code.Count + 16);
        foreach (var one in new Instructions(code))
        {
            if ((Op)(ushort)one[0] != Op.Store)
            {
                to.AddRange(one);
                continue;
            }
            uint type = module.Target(PointerOf(one[1])), old = module.Id(), chosen = module.Id();
            SpirvModule.Word(to, Op.Load, 4);
            to.AddRange([type, old, one[1]]);
            SpirvModule.Word(to, Op.Select, 6);
            to.AddRange([type, chosen, condition, wanted ? one[2] : old, wanted ? old : one[2]]);
            SpirvModule.Word(to, Op.Store, 3);
            to.AddRange([one[1], chosen]);
        }
        return to;
    }
}

/// <summary>Hands what a variable holds directly to its readers, and leaves out what nobody reads then. Most variables only carry a value from
/// one method to the next.</summary>
internal sealed class KernelTidy
{
    /// <summary>A structured choice or loop.</summary>
    private sealed class Construct
    {
        public uint Merge, Continue;
        /// <summary>The length of the log before the first block inside.</summary>
        public int Start;
        /// <summary>The blocks that follow the first one directly.</summary>
        public readonly List<uint> Inside = [];
        public readonly HashSet<uint> Written = [];
    }

    private readonly SpirvModule _module;
    private readonly List<uint> _words, _output;
    /// <summary>All variables, and pointers to a part of one. The path is null when it is not known.</summary>
    private readonly Dictionary<uint, (uint Variable, string? Path)> _places = [];
    /// <summary>What the parts of variables hold at this point.</summary>
    private readonly Dictionary<uint, Dictionary<string, uint>> _held = [];
    /// <summary>What they held before each change.</summary>
    private readonly List<(uint Variable, string? Path, uint Old, bool Written)> _log = [];
    private readonly List<Construct> _open = [];
    /// <summary>The variables that change inside each loop, by its first block.</summary>
    private readonly Dictionary<uint, HashSet<uint>> _loops = [];
    /// <summary>Results that are the same as an earlier one.</summary>
    private readonly Dictionary<uint, uint> _same = [];
    private readonly Dictionary<uint, (uint Condition, uint Then, uint Other)> _choices = [];
    private readonly Dictionary<uint, uint[]> _made = [];

    /// <summary>Results that are gone.</summary>
    public HashSet<uint> Gone { get; } = [];

    /// <param name="variables">What each variable holds at first, or zero if that is not known.</param>
    public KernelTidy(SpirvModule module, List<uint> words, IEnumerable<(uint Id, uint First)> variables)
    {
        _module = module;
        _words = words;
        _output = new(words.Count);
        foreach (var (id, first) in variables)
        {
            _places[id] = (id, "");
            _held[id] = first == 0 ? [] : new() { [""] = first };
        }
    }

    public List<uint> Run()
    {
        Look();
        Forward();
        Gone.UnionWith(_same.Keys);
        return Sweep();
    }

    /// <summary>Find what changes inside loops, and set aside variables that are used in another way than by reading and writing.</summary>
    private void Look()
    {
        var open = new List<(uint Merge, HashSet<uint> Written)>();
        uint label = 0;
        foreach (var one in new Instructions(_words))
        {
            var op = (Op)(ushort)one[0];
            var operands = one[OpShape.Operands(one)];
            if (op is Op.Load or Op.Store or Op.AccessChain) operands = operands[1..];
            foreach (uint operand in operands) if (_places.TryGetValue(operand, out var place)) _held.Remove(place.Variable);
            switch (op)
            {
                case Op.Label:
                    label = one[1];
                    while (open.Count > 0 && open[^1].Merge == label) open.RemoveAt(open.Count - 1);
                    break;
                case Op.LoopMerge:
                    open.Add((one[1], _loops[label] = []));
                    break;
                case Op.AccessChain when _places.TryGetValue(one[3], out var whole):
                    string? path = whole.Path;
                    foreach (uint index in one[4..])
                        path = path == null || _module.Whole(index) is not { } number ? null : path.Length == 0 ? $"{number}" : $"{path}.{number}";
                    _places[one[2]] = (whole.Variable, path);
                    break;
                case Op.Store when _places.TryGetValue(one[1], out var changed):
                    foreach (var loop in open) loop.Written.Add(changed.Variable);
                    break;
            }
        }
    }

    private bool IsKnown(uint pointer, out (uint Variable, string? Path) place) => _places.TryGetValue(pointer, out place) && _held.ContainsKey(place.Variable);

    private void Forward()
    {
        bool merges = false;
        uint label = 0;
        foreach (var one in new Instructions(_words))
        {
            int start = _output.Count;
            _output.AddRange(one);
            var copy = CollectionsMarshal.AsSpan(_output)[start..];
            foreach (ref uint operand in copy[OpShape.Operands(one)]) if (_same.TryGetValue(operand, out uint earlier)) operand = earlier;
            var op = (Op)(ushort)one[0];
            switch (op)
            {
                case Op.Label:
                    label = one[1];
                    Arrive(label);
                    break;
                case Op.LoopMerge:
                    foreach (uint variable in _loops[label]) Forget(variable);
                    _open.Add(new() { Merge = one[1], Continue = one[2], Start = _log.Count });
                    break;
                case Op.SelectionMerge:
                    _open.Add(new() { Merge = one[1], Start = _log.Count });
                    break;
                case Op.Branch when merges:
                    _open[^1].Inside.Add(one[1]);
                    break;
                case Op.BranchConditional when merges:
                    _open[^1].Inside.AddRange([one[2], one[3]]);
                    break;
                case Op.Switch when merges:
                    _open[^1].Inside.Add(one[2]);
                    for (int i = 4; i < one.Length; i += 2) _open[^1].Inside.Add(one[i]);
                    break;
                case Op.Store when IsKnown(copy[1], out var to):
                    if (to.Path == null) Forget(to.Variable);
                    else Write(to.Variable, to.Path, copy[2]);
                    break;
                case Op.Load when copy.Length == 4 && IsKnown(copy[3], out var from) && from.Path != null:
                    Read(copy, start, from.Variable, from.Path);
                    break;
                case Op.Select:
                    if (_choices.TryGetValue(copy[4], out var choice) && choice.Condition == copy[3]) copy[4] = choice.Then;
                    if (_choices.TryGetValue(copy[5], out choice) && choice.Condition == copy[3]) copy[5] = choice.Other;
                    if (copy[4] == copy[5]) Replace(copy[2], copy[4], start);
                    else _choices[copy[2]] = (copy[3], copy[4], copy[5]);
                    break;
                case Op.CompositeConstruct when _module.HasParts(copy[1], copy.Length - 3):
                    _made[copy[2]] = copy[3..].ToArray();
                    break;
                case Op.CompositeExtract:
                    Take(copy[1], copy[2], copy[3], copy[4..].ToArray(), start);
                    break;
            }
            merges = op is Op.LoopMerge or Op.SelectionMerge;
        }
    }

    private void Replace(uint result, uint value, int start)
    {
        _same[result] = value;
        CollectionsMarshal.SetCount(_output, start);
    }

    private void Read(ReadOnlySpan<uint> load, int start, uint variable, string path)
    {
        uint type = load[1], result = load[2];
        var held = _held[variable];
        // A larger part may be known.
        for (string part = path; ; part = part[..Math.Max(0, part.LastIndexOf('.'))])
        {
            if (held.TryGetValue(part, out uint value))
            {
                Take(type, result, value, [.. path[part.Length..].Split('.', StringSplitOptions.RemoveEmptyEntries).Select(uint.Parse)], start);
                break;
            }
            if (part.Length == 0) break;
        }
        Hold(variable, path, _same.GetValueOrDefault(result, result), false);
    }

    /// <summary>One part of a value, instead of the instruction that begins at start.</summary>
    private void Take(uint type, uint result, uint value, ReadOnlySpan<uint> path, int start)
    {
        for (; path.Length > 0 && _made.TryGetValue(value, out var parts); path = path[1..]) value = parts[path[0]];
        if (path.Length == 0) Replace(result, value, start);
        else if (_module.IsZero(value)) Replace(result, _module.Zero(type), start);
        else
        {
            CollectionsMarshal.SetCount(_output, start);
            SpirvModule.Word(_output, Op.CompositeExtract, 4 + path.Length);
            _output.AddRange([type, result, value]);
            _output.AddRange(path);
        }
    }

    /// <summary>What is known at the beginning of a block.</summary>
    private void Arrive(uint label)
    {
        var inner = _open.Count > 0 ? _open[^1] : null;
        if (inner != null && (label == inner.Merge || label == inner.Continue || inner.Inside.Contains(label)))
        {
            // It is reached from the first block of the construct, or from several blocks inside.
            for (int i = _log.Count - 1; i >= inner.Start; i--)
            {
                var (variable, path, old, written) = _log[i];
                if (written) inner.Written.Add(variable);
                if (path == null) continue;
                if (old == 0) _held[variable].Remove(path);
                else _held[variable][path] = old;
            }
            _log.RemoveRange(inner.Start, _log.Count - inner.Start);
            if (label != inner.Merge) return;
            _open.RemoveAt(_open.Count - 1);
            foreach (uint variable in inner.Written) Forget(variable);
        }
        // The block before a loop leads into it.
        else if (!_loops.ContainsKey(label))
            foreach (uint variable in _held.Keys) Forget(variable);
    }

    private void Hold(uint variable, string path, uint value, bool written)
    {
        var held = _held[variable];
        held.TryGetValue(path, out uint old);
        _log.Add((variable, path, old, written));
        if (value == 0) held.Remove(path);
        else held[path] = value;
    }

    private void Write(uint variable, string path, uint value)
    {
        foreach (string other in _held[variable].Keys.ToArray())
            if (other.Length == 0 || path.Length == 0 || other.StartsWith($"{path}.", StringComparison.Ordinal) || path.StartsWith($"{other}.", StringComparison.Ordinal))
                Hold(variable, other, 0, true);
        Hold(variable, path, value, true);
    }

    private void Forget(uint variable)
    {
        if (!_held.TryGetValue(variable, out var held)) return;
        foreach (string path in held.Keys.ToArray()) Hold(variable, path, 0, true);
        _log.Add((variable, null, 0, true));
    }

    /// <summary>Leave out results that nobody uses, and what is stored in variables that nobody reads.</summary>
    private List<uint> Sweep()
    {
        var starts = new List<int>();
        var uses = new Dictionary<uint, int>();
        var made = new Dictionary<uint, int>();
        var reads = new Dictionary<uint, int>();
        var writes = new Dictionary<uint, List<int>>();
        int at = 0;
        foreach (var one in new Instructions(_output))
        {
            foreach (uint operand in one[OpShape.Operands(one)]) CollectionsMarshal.GetValueRefOrAddDefault(uses, operand, out _)++;
            var op = (Op)(ushort)one[0];
            if (OpShape.IsPure(op)) made[one[2]] = starts.Count;
            if (op == Op.Load && IsKnown(one[3], out var from)) CollectionsMarshal.GetValueRefOrAddDefault(reads, from.Variable, out _)++;
            if (op == Op.Store && IsKnown(one[1], out var to)) (CollectionsMarshal.GetValueRefOrAddDefault(writes, to.Variable, out _) ??= []).Add(starts.Count);
            starts.Add(at);
            at += one.Length;
        }
        var unused = new Stack<int>(made.Where(one => !uses.ContainsKey(one.Key)).Select(one => one.Value));
        foreach (var (variable, stores) in writes) if (!reads.ContainsKey(variable)) foreach (int store in stores) unused.Push(store);
        var gone = new bool[starts.Count];
        var words = CollectionsMarshal.AsSpan(_output);
        while (unused.TryPop(out int index))
        {
            if (gone[index]) continue;
            gone[index] = true;
            var one = words.Slice(starts[index], (int)(words[starts[index]] >> 16));
            foreach (uint operand in one[OpShape.Operands(one)])
                if (--uses[operand] == 0 && made.TryGetValue(operand, out int source)) unused.Push(source);
            var op = (Op)(ushort)one[0];
            if (op != Op.Store) Gone.Add(one[2]);
            if (op == Op.Load && IsKnown(one[3], out var from) && --reads[from.Variable] == 0 && writes.TryGetValue(from.Variable, out var stores))
                foreach (int store in stores) unused.Push(store);
        }
        var left = new List<uint>(_output.Count);
        for (int i = 0; i < gone.Length; i++)
            if (!gone[i]) left.AddRange(words.Slice(starts[i], (int)(words[starts[i]] >> 16)));
        foreach (uint variable in _held.Keys) if (uses.GetValueOrDefault(variable) == 0) Gone.Add(variable);
        return left;
    }
}

/// <summary>What the words of an instruction mean.</summary>
internal static class OpShape
{
    /// <summary>The words that name values, variables or functions.</summary>
    internal static Range Operands(ReadOnlySpan<uint> one) => (Op)(ushort)one[0] switch
    {
        Op.Label or Op.Branch or Op.SelectionMerge or Op.LoopMerge or Op.Return or Op.Unreachable => 1..1,
        Op.BranchConditional or Op.Switch => 1..2,
        Op.Store => 1..3,
        Op.RayQueryInitialize or Op.RayQueryConfirmIntersection => 1..one.Length,
        Op.Load or Op.CompositeExtract => 3..4,
        Op.CompositeInsert or Op.VectorShuffle => 3..5,
        Op.ExtInst => 5..one.Length,
        _ => 3..one.Length
    };

    /// <summary>The instruction does nothing but calculate or read its result.</summary>
    internal static bool IsPure(Op op) => op is not (Op.Label or Op.Branch or Op.BranchConditional or Op.Switch or Op.SelectionMerge or Op.LoopMerge
        or Op.Return or Op.Unreachable or Op.Store or Op.FunctionCall or (>= Op.AtomicExchange and <= Op.AtomicOr)
        or Op.RayQueryInitialize or Op.RayQueryConfirmIntersection or Op.RayQueryProceed);
}

/// <summary>The instructions in a list of words, one after the other.</summary>
internal ref struct Instructions(List<uint> words)
{
    private readonly ReadOnlySpan<uint> _words = CollectionsMarshal.AsSpan(words);
    private int _start, _end;

    public readonly ReadOnlySpan<uint> Current => _words[_start.._end];
    public readonly Instructions GetEnumerator() => this;

    public bool MoveNext()
    {
        _start = _end;
        if (_start == _words.Length) return false;
        _end += (int)(_words[_start] >> 16);
        return true;
    }
}
