using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Duxel.Core;

namespace Duxel.Game;

/// <summary>One displacement at a fixed scene XZ in metres. Height is signed. Radius is the
/// initial half-width, Speed is radial metres per second. Age and Lifetime are in seconds.</summary>
public readonly record struct WaterImpulse3D(Vector2 Center, float Height, float Radius, float Age,
    float Speed, float Lifetime);

/// <summary>An immutable snapshot shared by drawings and surface queries. To leave a trail,
/// keep past centres fixed as the emitter moves and age them from the same simulation clock.</summary>
public sealed class WaterDisturbance3D
{
    private readonly record struct Wave(Vector2 Center, float Height, float InverseWidth,
        float CoreSquared, float Front, float ReachSquared);

    private readonly Wave[] _waves;
    private readonly int _count;
    public bool IsEmpty => _count == 0;

    public WaterDisturbance3D(ReadOnlySpan<WaterImpulse3D> impulses)
    {
        _waves = new Wave[impulses.Length];
        foreach (var p in impulses)
        {
            if (!Finite(p.Center) || !float.IsFinite(p.Height) || !float.IsFinite(p.Radius) || p.Radius <= 0 ||
                !float.IsFinite(p.Lifetime) || p.Lifetime <= 0 || !float.IsFinite(p.Age) || p.Age < 0 ||
                !float.IsFinite(p.Speed) || p.Speed < 0)
                throw new ArgumentOutOfRangeException(nameof(impulses));
            if (p.Height == 0 || p.Age >= p.Lifetime) continue;

            float travel = p.Speed * p.Age;
            float width = p.Radius + .14f * travel;
            // Round off the centre so the radial derivative is finite even at the point of impact.
            float core = p.Radius * .25f;
            float front = MathF.Sqrt(travel * travel + core * core);
            float reach = front + width;
            float left = 1 - p.Age / p.Lifetime;
            float height = p.Height * (left * left * (3 - 2 * left)) / MathF.Sqrt(1 + travel / p.Radius);
            if (!float.IsFinite(reach * reach) || core * core == 0 || !float.IsFinite(1 / width) || !float.IsFinite(height))
                throw new ArgumentOutOfRangeException(nameof(impulses));
            _waves[_count++] = new(p.Center, height, 1 / width, core * core, front, reach * reach - core * core);
        }
    }

    private static bool Finite(Vector2 p) => float.IsFinite(p.X) && float.IsFinite(p.Y);

    /// <summary>Return the signed local height in metres and its derivative (dh/dx, dh/dz).
    /// Outside the moving crests, both the height and slope smoothly reach zero.</summary>
    public float Sample(Vector2 sceneXZ, out Vector2 gradient)
    {
        if (!Finite(sceneXZ)) throw new ArgumentOutOfRangeException(nameof(sceneXZ));
        SamplePoint point = default;
        foreach (ref readonly var wave in _waves.AsSpan(0, _count))
            point.Add(wave, sceneXZ - wave.Center);
        gradient = point.Slope;
        return point.Rise;
    }

    private struct SamplePoint
    {
        public float Rise;
        public Vector2 Slope;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Add(in Wave wave, Vector2 delta)
        {
            float rr = delta.LengthSquared();
            if (rr >= wave.ReachSquared) return;
            float distance = MathF.Sqrt(rr + wave.CoreSquared);
            float t = (distance - wave.Front) * wave.InverseWidth;
            float t2 = t * t;
            if (t2 >= 1) return;
            // A crest and the troughs on either side. Differentiate the same compact polynomial.
            float w = 1 - t2, scale = wave.Height * w * w;
            Rise += scale * w * (1 - 9 * t2);
            Slope += delta * (-24 * t * scale * (1 - 3 * t2) * wave.InverseWidth / distance);
        }
    }

    /// <summary>Displace a point of a level water surface translated in XZ. For RefractiveWater,
    /// also change a positive bed depth by the local rise. Sample from the original vertex each frame.</summary>
    public UiMeshVertex Displace(UiMeshVertex vertex, Vector2 translation, bool refractive = false)
    {
        var p = vertex.Position;
        float rise = Sample(new Vector2(p.X, p.Z) + translation, out var slope);
        p.Y += rise;
        var uv = vertex.UV;
        if (refractive && uv.X > 0) uv.X = Math.Max(0, uv.X + rise);
        return vertex with { Position = p, Normal = Vector3.Normalize(new(-slope.X, 1, -slope.Y)), UV = uv };
    }

    private bool Intersects(Vector2 min, Vector2 max)
    {
        foreach (ref readonly var wave in _waves.AsSpan(0, _count))
            if (Vector2.DistanceSquared(wave.Center, Vector2.Clamp(wave.Center, min, max)) < wave.ReachSquared)
                return true;
        return false;
    }

    private readonly record struct Patch(int Offset, int Columns, int Rows);
    private readonly record struct Interval(float Min, float Max) : IComparable<Interval>
    {
        public int CompareTo(Interval other) => Min.CompareTo(other.Min);
    }

    // Project each circular support onto the rectangle. A distant wave does not refine a
    // long strip end or a gap between two independent wakes.
    private int Project(Vector2 min, Vector2 max, Span<Interval> xs, Span<Interval> zs)
    {
        int count = 0;
        foreach (ref readonly var wave in _waves.AsSpan(0, _count))
        {
            var delta = wave.Center - Vector2.Clamp(wave.Center, min, max);
            if (delta.LengthSquared() >= wave.ReachSquared) continue;
            float dx = MathF.Sqrt(wave.ReachSquared - delta.Y * delta.Y);
            float dz = MathF.Sqrt(wave.ReachSquared - delta.X * delta.X);
            xs[count] = new(wave.Center.X - dx, wave.Center.X + dx);
            zs[count] = new(wave.Center.Y - dz, wave.Center.Y + dz);
            count++;
        }
        return count;
    }

    // Keep the first flat sample on either side of each crest. Interior samples use
    // the same scene lattice as neighbouring rectangles, including across chunk seams.
    private static int AppendCuts(List<float> cuts, Span<Interval> intervals, float min, float max,
        float offset, float spacing)
    {
        intervals.Sort();
        int start = cuts.Count;
        cuts.Add(min);
        double origin = Math.Floor(((double)min + offset) / spacing) + 1;
        int end = checked((int)(Math.Ceiling(((double)max + offset) / spacing) - origin));
        int index = 0;
        foreach (var range in intervals)
        {
            if (index >= end) break;
            double lo = (double)range.Min / spacing - origin;
            double hi = (double)range.Max / spacing - origin;
            if (lo > index) index = (int)Math.Min(end, Math.Floor(lo));
            int limit = (int)Math.Clamp(Math.Ceiling(hi) + 1, 0, end);
            for (; index < limit; ++index)
            {
                // Round once, after multiplying the shared lattice index. Rounding a
                // separate start for each strip splits seams at decimal spacings.
                float position = (float)((origin + index) * spacing - offset);
                if (position > cuts[^1] && position < max) cuts.Add(position);
            }
        }
        cuts.Add(max);
        return cuts.Count - start;
    }

    private void SampleRow(ReadOnlySpan<float> xs, float offset, float z, Span<SamplePoint> row)
    {
        row.Clear();
        // Visit the affected columns of each wave in input order. Each vertex therefore
        // accumulates exactly the same floating-point terms as Sample.
        foreach (ref readonly var wave in _waves.AsSpan(0, _count))
        {
            float dz = z - wave.Center.Y;
            float reach = wave.ReachSquared - dz * dz;
            if (reach <= 0) continue;
            float radius = MathF.Sqrt(reach);
            float lo = wave.Center.X - radius, hi = wave.Center.X + radius;
            if (xs[0] + offset > hi || xs[^1] + offset < lo) continue;
            int left = xs.BinarySearch(lo - offset);
            int right = xs.BinarySearch(hi - offset);
            // Include one neighbour to cover rounding at a translated edge.
            int first = Math.Max(0, (left < 0 ? ~left : left) - 1);
            int last = Math.Min(xs.Length - 1, right < 0 ? ~right : right + 1);
            for (int i = first; i <= last; ++i)
                row[i].Add(wave, new(xs[i] + offset - wave.Center.X, dz));
        }
    }

    /// <summary>Refine only affected horizontal rectangles. Each consecutive four vertices
    /// start at min XZ, proceed along +Z, +X, -Z and use indices 012, 023. Translation is in
    /// scene metres. Retain the input for subsequent frames. The result is the input itself
    /// when unaffected, otherwise a short-lived mesh for Material3D.DisturbedWater.</summary>
    public UiMeshGeometry Deform(UiMeshGeometry mesh, Vector2 translation, float spacing = .125f)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        if (!Finite(translation)) throw new ArgumentOutOfRangeException(nameof(translation));
        if (!float.IsFinite(spacing) || spacing <= 0) throw new ArgumentOutOfRangeException(nameof(spacing));
        if (IsEmpty || !Intersects(new Vector2(mesh.Minimum.X, mesh.Minimum.Z) + translation,
            new Vector2(mesh.Maximum.X, mesh.Maximum.Z) + translation)) return mesh;
        var vertices = mesh.Vertices;
        var indices = mesh.Indices;
        if (mesh.RequiredJoints != 0 || vertices.Length % 4 != 0 || indices.Length / 6 != vertices.Length / 4 || indices.Length % 6 != 0)
            throw Rectangles();
        var patches = new Patch[vertices.Length / 4];
        Span<Interval> ranges = _count <= 128 ? stackalloc Interval[_count * 2] : new Interval[_count * 2];
        var xs = ranges[.._count];
        var zs = ranges[_count..];
        var cuts = new List<float>();
        int pointCount = 0, indexCount = 0, widest = 0;
        ReadOnlySpan<int> corners = [0, 1, 2, 0, 2, 3];
        for (int i = 0; i < vertices.Length; i += 4)
        {
            var a = vertices[i]; var b = vertices[i + 1]; var c = vertices[i + 2]; var d = vertices[i + 3];
            var start = a.Position;
            var end = c.Position;
            if (start.X >= end.X || start.Z >= end.Z || start.Y != end.Y ||
                b.Position != new Vector3(start.X, start.Y, end.Z) || d.Position != new Vector3(end.X, start.Y, start.Z))
                throw Rectangles();
            for (int k = 0; k < corners.Length; k++)
                if (indices[i / 4 * 6 + k] != i + corners[k]) throw Rectangles();

            var min = new Vector2(start.X, start.Z) + translation;
            var max = new Vector2(end.X, end.Z) + translation;
            int count = Project(min, max, xs, zs);
            if (count == 0)
            {
                pointCount = checked(pointCount + 4);
                indexCount = checked(indexCount + 6);
                continue;
            }
            int offset = cuts.Count;
            int columns = AppendCuts(cuts, xs[..count], start.X, end.X, translation.X, spacing);
            int rows = AppendCuts(cuts, zs[..count], start.Z, end.Z, translation.Y, spacing);
            patches[i / 4] = new(offset, columns, rows);
            widest = Math.Max(widest, columns);
            pointCount = checked(pointCount + columns * rows);
            indexCount = checked(indexCount + (columns - 1) * (rows - 1) * 6);
        }
        if (widest == 0) return mesh;

        // Allocate final arrays once. Large strips used to grow and copy both buffers
        // repeatedly before transferring ownership to the renderer.
        var points = new UiMeshVertex[pointCount];
        var order = new uint[indexCount];
        var samples = new SamplePoint[widest];
        int point = 0, index = 0;
        var positions = CollectionsMarshal.AsSpan(cuts);
        for (int i = 0; i < vertices.Length; i += 4)
        {
            var patch = patches[i / 4];
            if (patch.Columns == 0)
            {
                vertices.Slice(i, 4).CopyTo(points.AsSpan(point));
                foreach (int corner in corners) order[index++] = (uint)(point + corner);
                point += 4;
                continue;
            }

            var a = vertices[i]; var b = vertices[i + 1]; var c = vertices[i + 2]; var d = vertices[i + 3];
            var start = a.Position;
            var end = c.Position;
            var xCuts = positions.Slice(patch.Offset, patch.Columns);
            var zCuts = positions.Slice(patch.Offset + patch.Columns, patch.Rows);
            for (int row = 0; row < patch.Rows; row++)
            {
                float z = zCuts[row];
                float v = (z - start.Z) / (end.Z - start.Z);
                var left = Vector2.Lerp(a.UV, b.UV, v);
                var right = Vector2.Lerp(d.UV, c.UV, v);
                SampleRow(xCuts, translation.X, z + translation.Y, samples.AsSpan(0, patch.Columns));
                for (int col = 0; col < patch.Columns; col++)
                {
                    float x = xCuts[col];
                    float u = (x - start.X) / (end.X - start.X);
                    var sample = samples[col];
                    var normal = Vector3.Normalize(new(-sample.Slope.X, 1, -sample.Slope.Y));
                    uint k = (uint)point, next = k + (uint)patch.Columns;
                    points[point++] = a with { Position = new(x, start.Y + sample.Rise, z), Normal = normal,
                        UV = Vector2.Lerp(left, right, u) };
                    if (row + 1 == patch.Rows || col + 1 == patch.Columns) continue;
                    order[index++] = k; order[index++] = next; order[index++] = next + 1;
                    order[index++] = k; order[index++] = next + 1; order[index++] = k + 1;
                }
            }
        }
        var result = UiMeshGeometry.Wrap(points, order);
        result.MarkReplaced();
        return result;

        static ArgumentException Rectangles() => new("Expected horizontal rectangles with consecutive corners and indices 012, 023. Use Displace for custom grids.", nameof(mesh));
    }
}
