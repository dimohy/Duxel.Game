namespace Duxel.Game;

/// <summary>A place that jumps lead to: the end of a region, or the head of a loop.</summary>
internal sealed class FlowLabel
{
    /// <summary>The region needs its own construct because some jump leaves it from the middle.</summary>
    public bool Construct;
    public uint Number;
}

internal abstract class FlowNode;
internal sealed class FlowCode(List<uint> words, bool fails) : FlowNode
{
    public readonly List<uint> Words = words;
    /// <summary>These instructions may find an error.</summary>
    public readonly bool Fails = fails;
}
internal sealed class FlowList(List<FlowNode> items) : FlowNode { public readonly List<FlowNode> Items = items; }
internal sealed class FlowIf(uint condition, FlowNode then, FlowNode other) : FlowNode
{
    public readonly uint Condition = condition;
    public readonly FlowNode Then = then, Other = other;
    /// <summary>The loop that begins with this choice, and whether the condition keeps it going.</summary>
    public FlowLabel? Head;
    public bool Stays;
}
internal sealed class FlowLoop(FlowLabel head, FlowNode body, Turns turns) : FlowNode
{
    public readonly FlowLabel Head = head;
    public readonly FlowNode Body = body;
    public readonly Turns Turns = turns;
}
internal sealed class FlowRegion(FlowLabel end, FlowNode body) : FlowNode
{
    public readonly FlowLabel End = end;
    public readonly FlowNode Body = body;
}
internal sealed class FlowJump(FlowLabel to) : FlowNode { public readonly FlowLabel To = to; }

/// <summary>The end of the whole loop body for one element.</summary>
internal sealed class FlowReturn : FlowNode;

/// <summary>What an error can do to the number of turns of a loop. The element goes on with other values after it.</summary>
internal enum Turns
{
    /// <summary>The loop may never end.</summary>
    Open,
    /// <summary>The loop may begin with wrong numbers. Errors inside have no influence.</summary>
    Set,
    /// <summary>The number of turns is right in any case.</summary>
    Sure
}

/// <summary>Order, dominators and natural loops of a graph whose first node is the entry.</summary>
internal sealed class FlowGraph
{
    /// <summary>Reachable nodes so that every forward jump leads to a later one, and each node's position in it.</summary>
    public readonly int[] Sequence, Order;
    public readonly int[] Parent;
    public readonly List<int>[] Before;
    /// <summary>The heads of all loops that contain a node.</summary>
    public readonly HashSet<int>[] Loops;

    public FlowGraph(int[][] next)
    {
        int count = next.Length;
        Order = new int[count];
        Parent = new int[count];
        Before = new List<int>[count];
        Loops = new HashSet<int>[count];
        for (int i = 0; i < count; i++) (Order[i], Parent[i], Before[i], Loops[i]) = (-1, -1, [], []);
        var list = new List<int>();
        var stack = new Stack<(int Node, int Edge)>([(0, 0)]);
        var seen = new HashSet<int> { 0 };
        while (stack.TryPop(out var at))
        {
            if (at.Edge == next[at.Node].Length)
            {
                list.Add(at.Node);
                continue;
            }
            stack.Push((at.Node, at.Edge + 1));
            int to = next[at.Node][at.Edge];
            if (seen.Add(to)) stack.Push((to, 0));
        }
        list.Reverse();
        Sequence = [.. list];
        for (int i = 0; i < Sequence.Length; i++) Order[Sequence[i]] = i;
        foreach (int node in Sequence)
            foreach (int to in next[node].Distinct())
                Before[to].Add(node);
        for (bool changed = true; changed;)
        {
            changed = false;
            foreach (int node in Sequence.AsSpan(1))
            {
                int parent = -1;
                foreach (int before in Before[node])
                    if (before == 0 || Parent[before] >= 0) parent = parent < 0 ? before : Meet(parent, before);
                if (parent == Parent[node]) continue;
                Parent[node] = parent;
                changed = true;
            }
        }
        foreach (int node in Sequence)
            foreach (int head in next[node])
            {
                if (Order[head] > Order[node]) continue;
                if (!Dominates(head, node)) throw new KernelException("the jumps cross each other");
                // Everything that reaches the jump back without passing the head belongs to the loop.
                Loops[head].Add(head);
                var open = new Stack<int>([node]);
                while (open.TryPop(out int inner))
                    if (Loops[inner].Add(head))
                        foreach (int before in Before[inner]) open.Push(before);
            }
    }

    private int Meet(int a, int b)
    {
        while (a != b)
        {
            while (Order[a] > Order[b]) a = Parent[a];
            while (Order[b] > Order[a]) b = Parent[b];
        }
        return a;
    }

    public bool Dominates(int a, int b)
    {
        for (; b >= 0; b = Parent[b]) if (a == b) return true;
        return false;
    }
}

/// <summary>A translated basic block. Without a second target it always continues at the first; without any it jumps to
/// Leave, or ends the whole loop body when there is none.</summary>
internal sealed class FlowBlock
{
    public readonly FlowLabel Label = new();
    public FlowNode Code = new FlowList([]);
    public uint Condition;
    public FlowBlock? First, Second;
    public FlowLabel? Leave;
    /// <summary>For the head of a loop.</summary>
    public Turns Turns;
}

/// <summary>Turn branches into nested ifs and loops, as shader programs require. The order follows "Beyond Relooper"
/// (Ramsey, 2022), except that code reached by leaving a loop always stands behind that loop.</summary>
internal sealed class KernelFlow
{
    private readonly List<FlowBlock> _blocks = [];
    private readonly Dictionary<FlowBlock, int> _index = [];
    private readonly FlowGraph _graph;
    private readonly List<int>[] _inside, _after;
    private readonly bool[] _placed;

    /// <summary>The second function replaces a condition that leads out of a loop with several exits.</summary>
    public static FlowNode Build(FlowBlock entry, Func<FlowBlock, uint> leave)
    {
        var flow = new KernelFlow(entry);
        foreach (int block in flow.Exits()) flow._blocks[block].Condition = leave(flow._blocks[block]);
        return flow.Tree(0);
    }

    private KernelFlow(FlowBlock entry)
    {
        Add(entry);
        for (int i = 0; i < _blocks.Count; i++)
            foreach (var next in Next(_blocks[i]))
                Add(next);
        int count = _blocks.Count;
        _graph = new([.. _blocks.Select(b => Next(b).Select(n => _index[n]).ToArray())]);
        _inside = new List<int>[count];
        _after = new List<int>[count];
        _placed = new bool[count];
        for (int i = 0; i < count; i++) (_inside[i], _after[i]) = ([], []);
        foreach (int block in _graph.Sequence.AsSpan(1))
        {
            int parent = _graph.Parent[block];
            int left = -1;
            foreach (int head in _graph.Loops[parent])
                if (!_graph.Loops[block].Contains(head) && (left < 0 || _graph.Order[head] < _graph.Order[left])) left = head;
            if (left >= 0) _after[left].Add(block);
            else if (_graph.Before[block].Count(b => _graph.Order[b] < _graph.Order[block]) > 1) _inside[parent].Add(block);
            else continue;
            _placed[block] = true;
        }

        void Add(FlowBlock block)
        {
            if (_index.TryAdd(block, _blocks.Count)) _blocks.Add(block);
        }
    }

    /// <summary>The blocks that choose between staying in a loop and leaving it, for loops with more than one of them.</summary>
    private HashSet<int> Exits()
    {
        var found = new HashSet<int>();
        for (int head = 0; head < _blocks.Count; head++)
        {
            if (!_graph.Loops[head].Contains(head)) continue;
            int[] exits = [.. Enumerable.Range(0, _blocks.Count).Where(b => _graph.Loops[b].Contains(head) &&
                Next(_blocks[b]).Any(n => !_graph.Loops[_index[n]].Contains(head)))];
            if (exits.Length > 1) found.UnionWith(exits.Where(b => Next(_blocks[b]).Skip(1).Any()));
        }
        return found;
    }

    internal static IEnumerable<FlowBlock> Next(FlowBlock block)
    {
        if (block.First != null) yield return block.First;
        if (block.Second != null && block.Second != block.First) yield return block.Second;
    }

    private FlowNode Tree(int block)
    {
        FlowNode node = new FlowList([_blocks[block].Code, End(block)]);
        foreach (int next in _inside[block]) node = new FlowList([new FlowRegion(_blocks[next].Label, node), Tree(next)]);
        if (_graph.Loops[block].Contains(block)) node = new FlowLoop(_blocks[block].Label, node, _blocks[block].Turns);
        foreach (int next in _after[block]) node = new FlowList([new FlowRegion(_blocks[next].Label, node), Tree(next)]);
        return node;
    }

    private FlowNode End(int index)
    {
        var block = _blocks[index];
        if (block.First == null) return block.Leave == null ? new FlowReturn() : new FlowJump(block.Leave);
        var first = Go(index, block.First);
        if (block.Second == null || block.Second == block.First) return first;
        var choice = new FlowIf(block.Condition, first, Go(index, block.Second));
        bool stays = _graph.Loops[_index[block.First]].Contains(index);
        if (_graph.Loops[index].Contains(index) && stays != _graph.Loops[_index[block.Second]].Contains(index)) (choice.Head, choice.Stays) = (block.Label, stays);
        return choice;
    }

    private FlowNode Go(int from, FlowBlock to)
    {
        int index = _index[to];
        return _graph.Order[index] <= _graph.Order[from] || _placed[index] ? new FlowJump(to.Label) : Tree(index);
    }
}

/// <summary>Write nested ifs and loops as shader blocks. A jump that must leave several constructs at once
/// notes its destination in a variable and continues from the end of each one.</summary>
/// <param name="error">The variable with the first error of an element.</param>
/// <param name="opaque">A zero that the shader compiler does not know.</param>
internal sealed class KernelWriter(SpirvModule module, List<uint> output, uint finish, uint error, uint opaque)
{
    private sealed record Fall(FlowLabel Label, Fall? More);

    private sealed class Construct
    {
        public FlowLabel? Head;
        public uint Merge, Continue;
        public Fall? Ends;
        public bool Reached;
        /// <summary>Every turn looks for an error, and whether it has already done so.</summary>
        public bool Watched, Seen;
        public readonly List<FlowLabel> Pending = [];
    }

    private readonly List<Construct> _open = [];
    private bool _live = true;
    /// <summary>An error is possible in the code so far.</summary>
    private bool _fails;
    private uint _numbers;
    /// <summary>The variable that holds the destination of a jump over several constructs, or zero when there is none.</summary>
    public uint Pending { get; private set; }

    public void Write(FlowNode node)
    {
        while (Scan(node, null, [])) { }
        Emit(node, null);
        if (_live) Leave();
    }

    private void Leave()
    {
        Put(Op.FunctionCall, module.Void, module.Id(), finish);
        Put(Op.Return);
    }

    private static bool Contains(Fall? fall, FlowLabel label)
    {
        for (; fall != null; fall = fall.More) if (fall.Label == label) return true;
        return false;
    }

    /// <summary>Find regions that some jump leaves from the middle. Repeats until nothing changes.</summary>
    private static bool Scan(FlowNode node, Fall? fall, List<(FlowLabel? Head, Fall? Ends)> open)
    {
        switch (node)
        {
            case FlowList list:
                bool changed = false;
                for (int i = 0; i < list.Items.Count; i++) changed |= Scan(list.Items[i], i == list.Items.Count - 1 ? fall : null, open);
                return changed;
            case FlowIf choice:
                return Scan(choice.Then, fall, open) | Scan(choice.Other, fall, open);
            case FlowLoop loop:
                open.Add((loop.Head, fall));
                bool inner = Scan(loop.Body, new(loop.Head, null), open);
                open.RemoveAt(open.Count - 1);
                return inner;
            case FlowRegion region:
                var ends = new Fall(region.End, fall);
                if (!region.End.Construct) return Scan(region.Body, ends, open);
                open.Add((null, ends));
                bool found = Scan(region.Body, ends, open);
                open.RemoveAt(open.Count - 1);
                return found;
            case FlowJump jump:
                if (Contains(fall, jump.To) || open.Any(c => c.Head == jump.To || Contains(c.Ends, jump.To))) return false;
                if (jump.To.Construct) return false;
                return jump.To.Construct = true;
            default:
                return false;
        }
    }

    private void Put(Op op, params ReadOnlySpan<uint> words)
    {
        SpirvModule.Word(output, op, words.Length + 1);
        output.AddRange(words);
        if (op is Op.Return or Op.Unreachable or Op.Branch or Op.BranchConditional or Op.Switch) _live = false;
    }

    private void Label(uint id)
    {
        Put(Op.Label, id);
        _live = true;
    }

    private void Emit(FlowNode node, Fall? fall)
    {
        if (!_live) return;
        switch (node)
        {
            case FlowCode code:
                output.AddRange(code.Words);
                _fails |= code.Fails;
                break;
            case FlowList list:
                for (int i = 0; i < list.Items.Count; i++) Emit(list.Items[i], i == list.Items.Count - 1 ? fall : null);
                break;
            case FlowJump jump:
                if (!Contains(fall, jump.To)) Jump(jump.To);
                break;
            case FlowReturn:
                Leave();
                break;
            case FlowIf choice:
                uint merge = module.Id(), condition = choice.Condition;
                if (choice.Head != null && _open.FindLast(c => c.Head == choice.Head) is { Watched: true } own)
                {
                    own.Seen = true;
                    condition = module.Id();
                    uint calm = Calm(choice.Stays);
                    Put(choice.Stays ? Op.LogicalAnd : Op.LogicalOr, module.Bool, condition, choice.Condition, calm);
                }
                bool then = Does(choice.Then, fall), other = Does(choice.Other, fall), reached = !then || !other;
                if (!then && !other) break;
                uint first = then ? module.Id() : merge, second = other ? module.Id() : merge;
                Put(Op.SelectionMerge, merge, 0);
                Put(Op.BranchConditional, condition, first, second);
                if (then) reached |= Side(first, choice.Then);
                if (other) reached |= Side(second, choice.Other);
                Label(merge);
                if (!reached) Put(Op.Unreachable);
                break;

                bool Side(uint label, FlowNode side)
                {
                    Label(label);
                    Emit(side, fall);
                    if (!_live) return false;
                    Put(Op.Branch, merge);
                    return true;
                }
            case FlowLoop loop:
                bool late = _fails;
                _fails |= Fails(loop.Body);
                var turn = new Construct { Head = loop.Head, Merge = module.Id(), Continue = module.Id(), Ends = fall };
                turn.Watched = _fails && loop.Turns == Turns.Open;
                uint over = 0;
                if (late && loop.Turns == Turns.Set)
                {
                    over = module.Id();
                    uint calm = Calm(true), go = module.Id();
                    Put(Op.SelectionMerge, over, 0);
                    Put(Op.BranchConditional, calm, go, over);
                    Label(go);
                }
                int before = output.Count;
                uint head = module.Id(), body = module.Id();
                Put(Op.Branch, head);
                Label(head);
                Put(Op.LoopMerge, turn.Merge, turn.Continue, 0);
                Put(Op.Branch, body);
                Label(body);
                _open.Add(turn);
                Emit(loop.Body, new(loop.Head, null));
                if (_live) Put(Op.Branch, turn.Continue);
                _open.RemoveAt(_open.Count - 1);
                Label(turn.Continue);
                if (turn.Watched && !turn.Seen)
                {
                    uint calm = Calm(true);
                    Put(Op.BranchConditional, calm, head, turn.Merge);
                    turn.Reached = true;
                }
                else Put(Op.Branch, head);
                Finish(turn, before);
                if (over == 0) break;
                if (_live) Put(Op.Branch, over);
                Label(over);
                break;
            case FlowRegion region:
                var ends = new Fall(region.End, fall);
                if (!region.End.Construct)
                {
                    Emit(region.Body, ends);
                    break;
                }
                var once = new Construct { Merge = module.Id(), Ends = ends };
                int start = output.Count;
                uint inside = module.Id();
                uint zero = module.Constant(0u);
                Put(Op.SelectionMerge, once.Merge, 0);
                Put(Op.Switch, zero, inside);
                Label(inside);
                _open.Add(once);
                Emit(region.Body, ends);
                if (_live)
                {
                    once.Reached = true;
                    Put(Op.Branch, once.Merge);
                }
                _open.RemoveAt(_open.Count - 1);
                Finish(once, start);
                break;
        }
    }

    /// <summary>Whether the element has had no error yet, or the opposite. The answer has to depend on the element: Elements run in groups,
    /// and Intel's compiler mixes up the ways out of a loop when one of them is the same for the whole group.</summary>
    private uint Calm(bool isCalm)
    {
        uint site = module.Id(), any = module.Id(), answer = module.Id();
        Put(Op.Load, module.UInt, site, error);
        Put(Op.IAdd, module.UInt, any, site, opaque);
        Put(isCalm ? Op.IEqual : Op.INotEqual, module.Bool, answer, any, module.Constant(0u));
        return answer;
    }

    private static bool Fails(FlowNode node) => node switch
    {
        FlowCode code => code.Fails,
        FlowList list => list.Items.Any(Fails),
        FlowIf choice => Fails(choice.Then) || Fails(choice.Other),
        FlowLoop loop => Fails(loop.Body),
        FlowRegion region => Fails(region.Body),
        _ => false
    };

    private static bool Does(FlowNode node, Fall? fall) => node switch
    {
        FlowJump jump => !Contains(fall, jump.To),
        FlowList list => list.Items.Any(i => Does(i, i == list.Items[^1] ? fall : null)),
        FlowCode code => code.Words.Count > 0,
        _ => true
    };

    private void Finish(Construct construct, int start)
    {
        Label(construct.Merge);
        if (!construct.Reached)
        {
            Put(Op.Unreachable);
            return;
        }
        if (construct.Pending.Count == 0) return;
        // Forget an older destination before the construct begins.
        var reset = new List<uint>();
        SpirvModule.Word(reset, Op.Store, 3);
        reset.Add(Pending);
        reset.Add(module.Constant(0u));
        output.InsertRange(start, reset);
        uint value = module.Id();
        Put(Op.Load, module.UInt, value, Pending);
        foreach (var label in construct.Pending)
        {
            uint same = module.Id(), go = module.Id(), next = module.Id();
            Put(Op.IEqual, module.Bool, same, value, module.Constant(label.Number));
            Put(Op.SelectionMerge, next, 0);
            Put(Op.BranchConditional, same, go, next);
            Label(go);
            Jump(label);
            Label(next);
        }
    }

    private void Jump(FlowLabel to)
    {
        int found = _open.Count - 1;
        while (found >= 0 && _open[found].Head != to && !Contains(_open[found].Ends, to)) found--;
        if (found < 0) throw new KernelException("the jumps cannot be nested");
        int loop = _open.FindLastIndex(c => c.Head != null);
        var target = _open[found];
        if (target.Head != null ? loop == found : found == _open.Count - 1)
        {
            if (target.Head == to) Put(Op.Branch, target.Continue);
            else
            {
                target.Reached = true;
                Put(Op.Branch, target.Merge);
            }
            return;
        }
        var exit = _open[loop > found ? loop : _open.Count - 1];
        if (to.Number == 0) to.Number = ++_numbers;
        if (!exit.Pending.Contains(to)) exit.Pending.Add(to);
        if (Pending == 0) Pending = module.Id();
        exit.Reached = true;
        Put(Op.Store, Pending, module.Constant(to.Number));
        Put(Op.Branch, exit.Merge);
    }
}
