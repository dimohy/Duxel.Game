using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Duxel.Core;

namespace Duxel.Game;

/// <summary>Part and first triangle index identify the original mesh. Coordinates are B and C weights.</summary>
public readonly record struct MeshRayHit(int Part, int FirstIndex, float Distance, Vector2 Coordinates, Vector3 Normal);

/// <summary>Ray queries on rigid and skinned meshes. Submit the same topology to refit a previous tree.
/// Call Begin, Add for every part, and End on the producer. Between updates queries are thread-safe.</summary>
/// <remarks>The body of a Gpu.For loop can call Occluded and Intersect too. There the ray hardware of the graphics adapter answers. An
/// adapter without it searches the same tree as the CPU. The first loop after End sends the triangles. Hits have the same numbers as on
/// the CPU. Only where a ray meets an edge, or two surfaces at the same distance, the choice may differ. An invalid ray hits nothing and
/// is reported as an error after the loop.</remarks>
public sealed class MeshRayScene
{
    internal struct Bounds
    {
        public Vector3 Min, Max;
        public int First, Count;
        public static Bounds Empty => new() { Min = new(float.MaxValue), Max = new(float.MinValue) };

        public void Extend(Vector3 p)
        {
            Min = Vector3.Min(Min, p);
            Max = Vector3.Max(Max, p);
        }

        public void Extend(in Bounds b)
        {
            Min = Vector3.Min(Min, b.Min);
            Max = Vector3.Max(Max, b.Max);
        }

        public readonly float Area()
        {
            var e = Max - Min;
            return e.X * e.Y + e.Y * e.Z + e.Z * e.X;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly bool Hit(Vector3 origin, Vector3 inverse, float near, float far)
        {
            var a = (Min - origin) * inverse;
            var b = (Max - origin) * inverse;
            var low = Vector3.Min(a, b);
            var high = Vector3.Max(a, b);
            float start = MathF.Max(MathF.Max(low.X, low.Y), MathF.Max(low.Z, near));
            float end = MathF.Min(MathF.Min(high.X, high.Y), MathF.Min(high.Z, far));
            return start <= end;
        }
    }

    /// <summary>The corners lie 16 bytes apart, a form that graphics adapters read directly.</summary>
    [StructLayout(LayoutKind.Sequential, Size = 48)]
    internal struct Triangle
    {
        public Vector3 A;
        public int Part;
        public Vector3 B;
        public int First;
        public Vector3 C;
        public readonly Vector3 Center => (A + B + C) / 3f;
        public readonly Vector3 Normal => Vector3.Normalize(Vector3.Cross(B - A, C - A));
        public readonly void Expand(ref Bounds b) { b.Extend(A); b.Extend(B); b.Extend(C); }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly bool Hit(in Ray3D ray, float near, float far, out float distance, out Vector2 uv)
        {
            distance = 0;
            uv = default;
            Vector3 e1 = B - A, e2 = C - A, p = Vector3.Cross(ray.Direction, e2);
            float det = Vector3.Dot(e1, p);
            if (MathF.Abs(det) < 1e-20f) return false;
            float inv = 1 / det;
            Vector3 off = ray.Origin - A;
            float a = Vector3.Dot(off, p) * inv;
            if (a < 0 || a > 1) return false;
            Vector3 q = Vector3.Cross(off, e1);
            float b = Vector3.Dot(ray.Direction, q) * inv;
            if (b < 0 || a + b > 1) return false;
            distance = Vector3.Dot(e2, q) * inv;
            uv = new(a, b);
            return distance > near && distance < far;
        }
    }

    private const int Bins = 12;
    private Vector3[] _positions = [];
    private Triangle[] _triangles = [];
    private Bounds[] _nodes = [];
    private int[] _order = [];
    private int _count, _previous, _used;
    private bool _building;
    private readonly object _treeGate = new();
    private volatile bool _treePending;
    public int Triangles => _count;

    /// <summary>Rises with every finished submission, so that a copy of the triangles knows when it is outdated.</summary>
    internal int Version { get; private set; }

    /// <summary>The triangles of the finished submission.</summary>
    internal ReadOnlySpan<Triangle> Finished => !_building ? _triangles.AsSpan(0, _count)
        : throw new InvalidOperationException("Finish the mesh submission before casting rays.");

    public void Begin()
    {
        if (_building) throw new InvalidOperationException("A submission is already open.");
        _building = true;
        _previous = _count;
        _count = 0;
    }

    public void Add(int part, UiMeshGeometry mesh, in Matrix4x4 world, ReadOnlySpan<Matrix4x4> joints = default)
    {
        if (!_building) throw new InvalidOperationException("Call Begin before submitting geometry.");
        if (joints.Length < mesh.RequiredJoints) throw new ArgumentException("Missing joint matrices.");
        if (_positions.Length < mesh.Vertices.Length) _positions = new Vector3[mesh.Vertices.Length];
        int n = 0;
        foreach (ref readonly var vertex in mesh.Vertices)
        {
            var matrix = vertex.Weights == default ? world : vertex.SkinTransform(joints) * world;
            var position = Vector3.Transform(vertex.Position, matrix);
            if (!float.IsFinite(position.LengthSquared())) throw new ArgumentException("Nonfinite transformed vertex.");
            _positions[n++] = position;
        }
        Append(part, _positions.AsSpan(0, n), MemoryMarshal.Cast<uint, int>(mesh.Indices));
    }

    /// <summary>Adds already deformed world-space triangles, without building a temporary display mesh.
    /// The inputs can be reused as soon as the call returns. Hit indices refer to the given index span.</summary>
    public void AddTriangles(int part, ReadOnlySpan<Vector3> positions, ReadOnlySpan<int> indices)
        => AddTriangles(positions, indices, [new TriangleGroup(part, 0, indices.Length)]);

    /// <summary>Index range for one part. A second scene can receive the same triangles for an isolated layer.</summary>
    public readonly record struct TriangleGroup(int Part, int First, int Count, MeshRayScene? Layer = null);

    /// <summary>Submit multiple parts of a shared vertex buffer. Validate the complete submission
    /// before appending to any scene. Each part keeps its own local hit index. All receiving scenes
    /// must be open on this producer and the input buffers can be reused on return.</summary>
    public void AddTriangles(ReadOnlySpan<Vector3> positions, ReadOnlySpan<int> indices, ReadOnlySpan<TriangleGroup> groups)
    {
        if (!_building) throw new InvalidOperationException("Call Begin before submitting geometry.");
        foreach (var p in positions)
            if (!float.IsFinite(p.LengthSquared())) throw new ArgumentException("Nonfinite vertex.", nameof(positions));
        foreach (ref readonly var g in groups)
        {
            if (g.Layer != null && (g.Layer == this || !g.Layer._building))
                throw new InvalidOperationException("Each additional layer must be a separate open scene.");
            if (g.Count % 3 != 0) throw new ArgumentException("Incomplete triangle.", nameof(groups));
            foreach (int index in indices.Slice(g.First, g.Count))
                if ((uint)index >= (uint)positions.Length) throw new ArgumentOutOfRangeException(nameof(indices));
        }
        foreach (ref readonly var g in groups)
        {
            int begin = _count;
            Append(g.Part, positions, indices.Slice(g.First, g.Count));
            if (g.Layer is not { } layer) continue;
            int length = _count - begin;
            layer.Reserve(length);
            _triangles.AsSpan(begin, length).CopyTo(layer._triangles.AsSpan(layer._count));
            layer._count += length;
        }
    }

    private void Reserve(int count)
    {
        int next = checked(_count + count);
        if (_triangles.Length < next) Array.Resize(ref _triangles, Math.Max(next, Math.Max(64, _triangles.Length * 2)));
    }

    private void Append(int part, ReadOnlySpan<Vector3> positions, ReadOnlySpan<int> indices)
    {
        Reserve(indices.Length / 3);
        for (int i = 0; i < indices.Length; i += 3)
        {
            ref var tri = ref _triangles[_count++];
            tri.A = positions[indices[i]];
            tri.B = positions[indices[i + 1]];
            tri.C = positions[indices[i + 2]];
            tri.First = i;
            tri.Part = part;
        }
    }

    public void End(bool rebuild = false) => End(rebuild, deferCpuTree: false);

    /// <summary>Close the submission. Hardware ray queries build a separate tree from the
    /// triangles. Defer the CPU tree until the first software query to avoid building both.
    /// This also handles a software fallback after a hardware-only frame.</summary>
    public void End(bool rebuild, bool deferCpuTree)
    {
        if (!_building) throw new InvalidOperationException("No submission to finish.");
        _building = false;
        Version++;
        if (_count == 0 || _count != _previous || rebuild) _used = 0;
        _treePending = _count != 0;
        if (_treePending && !deferCpuTree) EnsureTree();
    }

    private void EnsureTree()
    {
        lock (_treeGate)
        {
            if (!_treePending) return;
            BuildTree();
            _treePending = false;
        }
    }

    private void BuildTree()
    {
        if (_used == 0)
        {
            if (_nodes.Length < checked(_count * 2)) _nodes = new Bounds[_count * 2];
            if (_order.Length < _count) _order = new int[_count];
            for (int i = 0; i < _count; ++i) _order[i] = i;
            _used = 0;
            Divide(0, _count, 0);
            return;
        }
        // Parent indices precede both children. Internal nodes store the index after the subtree.
        for (int i = _used - 1; i >= 0; --i)
        {
            ref var node = ref _nodes[i];
            var bounds = Bounds.Empty;
            if (node.Count == 0)
            {
                ref var left = ref _nodes[i + 1];
                bounds.Extend(left);
                bounds.Extend(_nodes[left.Count == 0 ? left.First : i + 2]);
            }
            else
                for (int k = node.First; k < node.First + node.Count; ++k)
                    _triangles[_order[k]].Expand(ref bounds);
            node.Min = bounds.Min;
            node.Max = bounds.Max;
        }
    }

    private void Divide(int first, int end, int depth)
    {
        ref var node = ref _nodes[_used++];
        node = Bounds.Empty;
        var centers = Bounds.Empty;
        for (int i = first; i < end; ++i)
        {
            ref var tri = ref _triangles[_order[i]];
            tri.Expand(ref node);
            centers.Extend(tri.Center);
        }
        node.First = first;
        node.Count = end - first;
        if (node.Count <= 4 || depth >= 48) return;

        // Binned surface-area cost, determined by geometry rather than triangle submission order.
        var extent = centers.Max - centers.Min;
        Span<Bounds> bins = stackalloc Bounds[Bins];
        Span<float> costs = stackalloc float[Bins - 1];
        float best = node.Area() * (node.Count - 1);
        int dimension = -1;
        float cut = 0;
        for (int axis = 0; axis < 3; axis++)
        {
            if (extent[axis] <= 1e-8f) continue;
            bins.Fill(Bounds.Empty);
            float left = centers.Min[axis], step = Bins / extent[axis];
            for (int i = first; i < end; ++i)
            {
                ref var tri = ref _triangles[_order[i]];
                ref var bin = ref bins[Math.Clamp((int)((tri.Center[axis] - left) * step), 0, Bins - 1)];
                tri.Expand(ref bin);
                bin.Count++;
            }
            var total = Bounds.Empty;
            for (int k = Bins - 1; k > 0; k--)
            {
                total.Extend(bins[k]);
                total.Count += bins[k].Count;
                costs[k - 1] = total.Count == 0 ? float.PositiveInfinity : total.Count * total.Area();
            }
            total = Bounds.Empty;
            for (int k = 0; k < Bins - 1; k++)
            {
                total.Extend(bins[k]);
                total.Count += bins[k].Count;
                if (total.Count == 0) continue;
                float cost = total.Count * total.Area() + costs[k];
                if (cost >= best) continue;
                best = cost;
                dimension = axis;
                cut = left + (k + 1) / step;
            }
        }
        if (dimension == -1) return;
        int mid = first;
        for (int i = first; i < end; ++i)
        {
            if (_triangles[_order[i]].Center[dimension] >= cut) continue;
            (_order[mid], _order[i]) = (_order[i], _order[mid]);
            ++mid;
        }
        if (mid == first || mid == end) return;
        Divide(first, mid, depth + 1);
        Divide(mid, end, depth + 1);
        node.First = _used;
        node.Count = 0;
    }

    /// <summary>Test a segment in ray units. The optional callback rejects holes in alpha-tested geometry.</summary>
    public bool Occluded(in Ray3D ray, float near, float far, Func<MeshRayHit, bool>? accept = null) =>
        Trace(ray, near, far, true, accept, out _);

    /// <summary>Find the closest accepted hit. Use a unit direction for distances in world units.</summary>
    public bool Intersect(in Ray3D ray, float near, float far, out MeshRayHit hit, Func<MeshRayHit, bool>? accept = null) =>
        Trace(ray, near, far, false, accept, out hit);

    internal static bool IsSegment(in Ray3D ray, float near, float far) => near >= 0 && far > near && ray.Direction.LengthSquared() > 0 &&
        float.IsFinite(ray.Direction.LengthSquared()) && float.IsFinite(ray.Origin.LengthSquared());

    private bool Trace(in Ray3D ray, float near, float far, bool any, Func<MeshRayHit, bool>? accept, out MeshRayHit hit)
    {
        if (_building) throw new InvalidOperationException("Finish the mesh submission before casting rays.");
        if (!IsSegment(ray, near, far)) throw new ArgumentException("Expected a finite ray and a valid forward segment.");
        if (_treePending) EnsureTree();
        static float Inverse(float f) => MathF.Abs(f) > 1e-30f ? 1 / f : MathF.CopySign(1e30f, f);
        var inverse = new Vector3(Inverse(ray.Direction.X), Inverse(ray.Direction.Y), Inverse(ray.Direction.Z));
        bool found = false;
        hit = default;
        for (int i = 0; i < _used;)
        {
            ref readonly var node = ref _nodes[i];
            ++i;
            if (!node.Hit(ray.Origin, inverse, near, far))
            {
                if (node.Count == 0) i = node.First;
                continue;
            }
            for (int j = node.First, limit = node.First + node.Count; j < limit; ++j)
            {
                ref readonly var tri = ref _triangles[_order[j]];
                if (!tri.Hit(ray, near, far, out float t, out var uv)) continue;
                if (any && accept == null) return true;
                var candidate = new MeshRayHit(tri.Part, tri.First, t, uv, tri.Normal);
                if (accept != null && !accept(candidate)) continue;
                hit = candidate;
                if (any) return true;
                found = true;
                far = t;
            }
        }
        return found;
    }
}
