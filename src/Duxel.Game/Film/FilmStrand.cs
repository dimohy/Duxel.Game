using System.Numerics;

namespace Duxel.Game;

/// <summary>A chain of equal-length segments suspended from a moving pivot in a Y-up world.
/// Bake once at a fixed rate and sample offsets in any order. Units are metres and seconds.</summary>
public sealed class FilmStrand
{
    private readonly Vector3[] _offsets;
    private readonly float _step;
    public int Segments { get; }
    public float Length { get; }
    public int SampleRate { get; }
    public double Duration => (double)(_offsets.Length / Segments - 1) / SampleRate;

    /// <summary>The strand starts vertical with the velocity of the pivot. For a shot starting in
    /// motion, include a lead-in. The optional callback adds acceleration in world axes at a given
    /// time and fraction along the strand. Damping is the rate of velocity decay per second.</summary>
    public FilmStrand(ReadOnlySpan<Vector3> pivots, int sampleRate, float length, int segments,
        float damping = 3, Func<double, float, Vector3>? acceleration = null)
    {
        if (pivots.Length < 2) throw new ArgumentException("Provide at least two pivot samples.", nameof(pivots));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(segments);
        if (!float.IsFinite(length) || length / segments <= 0) throw new ArgumentOutOfRangeException(nameof(length));
        if (!float.IsFinite(damping) || damping < 0) throw new ArgumentOutOfRangeException(nameof(damping));
        foreach (var p in pivots)
            if (!float.IsFinite(p.LengthSquared()))
                throw new ArgumentException("Pivot positions must be finite.", nameof(pivots));
        Length = length;
        SampleRate = sampleRate;
        Segments = segments;
        _step = length / segments;
        _offsets = new Vector3[checked(pivots.Length * segments)];
        for (int j = 0; j < segments; j++)
            _offsets[j] = _offsets[segments + j] = -Vector3.UnitY * ((j + 1f) / segments * length);
        float dt = 1f / sampleRate;
        float drag = MathF.Exp(-dt * damping);
        var gravity = -Vector3.UnitY * (9.80665f * dt * dt);
        for (int i = 2; i < pivots.Length; i++)
        {
            // Verlet in the moving pivot's frame. Constant velocity causes no swing.
            var move = (pivots[i] - pivots[i - 1]) - (pivots[i - 1] - pivots[i - 2]);
            int start = i * segments;
            var row = _offsets.AsSpan(start, segments);
            for (int j = 0; j < segments; j++)
            {
                int k = start + j - segments;
                var last = _offsets[k];
                row[j] = last + drag * (last - _offsets[k - segments]) + gravity - move;
                if (acceleration != null)
                    row[j] += acceleration((double)(i - 1) / sampleRate, (j + 1f) / segments) * (dt * dt);
            }
            // Relax the internal constraints in both directions. The pivot stays fixed.
            for (int pass = 0; pass < 8 && segments > 1; pass++)
            {
                row[0] = Segment(row[0]);
                for (int j = 1; j < segments; j++)
                {
                    int k = (pass & 1) == 0 ? j : segments - j;
                    var delta = row[k] - row[k - 1];
                    var correction = .5f * (delta - Segment(delta));
                    row[k - 1] += correction;
                    row[k] -= correction;
                }
            }
            Fit(row);
        }
    }

    /// <summary>Write Segments + 1 points relative to the actual pivot, beginning at zero.
    /// Enforce the length again after interpolation, including between recorded samples.</summary>
    public void Sample(double seconds, Span<Vector3> offsets)
    {
        if (!(seconds >= 0 && seconds <= Duration)) throw new ArgumentOutOfRangeException(nameof(seconds));
        if (offsets.Length != Segments + 1) throw new ArgumentException("Include one point for the pivot.", nameof(offsets));
        offsets[0] = default;
        double t = seconds * SampleRate;
        int first = Math.Min((int)t, _offsets.Length / Segments - 1) * Segments;
        if (first == _offsets.Length - Segments || t == (int)t)
        {
            _offsets.AsSpan(first, Segments).CopyTo(offsets[1..]);
            return;
        }
        for (int i = 0; i < Segments; i++)
            offsets[i + 1] = Vector3.Lerp(_offsets[first + i], _offsets[first + Segments + i], (float)(t - (int)t));
        Fit(offsets[1..]);
    }

    private void Fit(Span<Vector3> points)
    {
        var previous = Vector3.Zero;
        foreach (ref var point in points)
            previous = point = previous + Segment(point - previous);
    }

    private Vector3 Segment(Vector3 delta)
    {
        float distance = delta.Length();
        if (!(distance > 0 && float.IsFinite(distance)))
            throw new ArgumentException("The strand collapsed. Check the motion, force and sampling rate.");
        return delta / distance * _step;
    }
}
