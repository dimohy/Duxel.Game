using System.Numerics;

namespace Duxel.Game;

/// <summary>A damped pendulum suspended from a moving point in a Y-up scene. Positions and length
/// are in metres. Bake an evenly sampled pivot track once, then seek to any point in the film.</summary>
public sealed class FilmPendulum
{
    private readonly FilmStrand _strand;
    public float Length => _strand.Length;
    public int SampleRate => _strand.SampleRate;
    public double Duration => _strand.Duration;

    public FilmPendulum(ReadOnlySpan<Vector3> pivots, int sampleRate, float length, float damping = 3)
        => _strand = new(pivots, sampleRate, length, 1, damping);

    /// <summary>Add this vector to the current pivot to get the position of the suspended object.</summary>
    public Vector3 Offset(double seconds)
    {
        Span<Vector3> points = stackalloc Vector3[2];
        _strand.Sample(seconds, points);
        return points[1];
    }
}
