using System.Numerics;

namespace Duxel.Game;

/// <summary>A stable object id and its optional owner. Objects can have geometry, children, or both.</summary>
public readonly record struct ObjectNode(string Key, string? Parent = null);

/// <summary>An immutable forest. Indices match the source order, even if children are declared first.
/// Local transforms are applied before their parents (System.Numerics row vectors).</summary>
public sealed class ObjectHierarchy
{
    private readonly ObjectNode[] _nodes;
    private readonly int[] _parents, _order;
    private readonly Dictionary<string, int> _indices = new(StringComparer.Ordinal);

    public int Count => _nodes.Length;
    public ObjectNode this[int index] => _nodes[index];
    public ReadOnlySpan<int> ParentFirst => _order;
    public int Parent(int index) => _parents[index];
    public int IndexOf(string key) => _indices.GetValueOrDefault(key, -1);

    public ObjectHierarchy(IEnumerable<ObjectNode> nodes)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        _nodes = nodes.ToArray();
        _parents = new int[Count];
        _order = new int[Count];
        for (int i = 0; i < Count; i++)
            if (string.IsNullOrWhiteSpace(_nodes[i].Key) || !_indices.TryAdd(_nodes[i].Key, i))
                throw new ArgumentException("Empty or duplicate object key.", nameof(nodes));

        // Each node has at most one parent. Order a chain iteratively so even a
        // deeply nested or cyclic network document cannot exhaust the stack.
        for (int i = 0; i < Count; i++)
        {
            var parent = _nodes[i].Parent;
            _parents[i] = parent == null ? -1 : IndexOf(parent);
            if (parent != null && _parents[i] < 0)
                throw new ArgumentException("Unknown parent object.", nameof(nodes));
        }
        var state = new byte[Count];
        int written = 0;
        for (int i = 0; i < Count; i++)
        {
            int top = Count, cursor = i;
            while (cursor >= 0 && state[cursor] == 0)
            {
                state[cursor] = 1;
                _order[--top] = cursor;
                cursor = _parents[cursor];
            }
            if (cursor >= 0 && state[cursor] == 1)
                throw new ArgumentException("Cyclic object hierarchy.", nameof(nodes));
            while (top < Count)
            {
                int next = _order[top++];
                state[next] = 2;
                _order[written++] = next;
            }
        }
    }

    public bool Contains(int ancestor, int node)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(ancestor);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(ancestor, Count);
        ArgumentOutOfRangeException.ThrowIfNegative(node);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(node, Count);
        for (; node >= 0; node = _parents[node])
            if (node == ancestor) return true;
        return false;
    }

    /// <summary>Compose one pose in linear time without allocations. Input and output can be the same span.</summary>
    public void Compose(ReadOnlySpan<Matrix4x4> local, Span<Matrix4x4> world)
    {
        if (local.Length < Count || world.Length < Count || local.Overlaps(world, out int offset) && offset != 0)
            throw new ArgumentException("Expected an independent or identical transform buffer per object.");
        foreach (int node in _order)
        {
            int parent = _parents[node];
            world[node] = parent < 0 ? local[node] : local[node] * world[parent];
        }
    }
}
