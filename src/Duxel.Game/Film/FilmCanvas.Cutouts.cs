using System.Numerics;
using System.Runtime.InteropServices;
using Duxel.Core;

namespace Duxel.Game;

public sealed partial class FilmCanvas
{
    /// <summary>An edge of a contour from its first point, and the heights between which it crosses sample lines.</summary>
    private readonly record struct CutEdge(float Top, float Bottom, double X, double Y, double Width, double Height);

    private float[] _cutDeltas = [];
    private CutEdge[] _cutEdges = [];
    private int[] _cutReached = [];

    /// <summary>Paint a flat, orthographic cutout. Supply contours back to front. The visible sheet
    /// replaces depth where its coverage reaches a half pixel. Pass null for ink that should leave
    /// the underlying surface depth unchanged. Unlike Fill, samples shallow edges at multiple heights.</summary>
    public void Cutout(ReadOnlySpan<Vector2> contour, UiColor color, float? depth, int samples = 4)
    {
        if (depth is { } z && !(z is >= 0 and <= 1)) throw new ArgumentOutOfRangeException(nameof(depth));
        if (samples is < 1 or > 16) throw new ArgumentOutOfRangeException(nameof(samples));
        if (contour.Length < 3 || color.Rgba >> 24 == 0) return;
        int count = contour.Length, width = Target.Width;
        if (_points.Length < count)
        {
            int capacity = Math.Max(count, _points.Length * 2);
            _points = new Vector2[capacity];
            _crossings = new float[capacity];
        }
        if (_cutDeltas.Length < width + 1) _cutDeltas = new float[width + 1];
        float top = Target.Height, bottom = 0, left = width, right = 0;
        for (int i = 0; i < count; i++)
        {
            var p = _points[i] = Vector2.Transform(contour[i], Transform);
            if (!float.IsFinite(p.X) || !float.IsFinite(p.Y))
                throw new ArgumentException("Cutout coordinates must be finite.", nameof(contour));
            top = Math.Min(top, p.Y);
            bottom = Math.Max(bottom, p.Y);
            left = Math.Min(left, p.X);
            right = Math.Max(right, p.X);
        }
        if (left >= right || top >= bottom) return;

        // Sample lines go down, so sorted edges join once and leave once. A line then looks at the few edges it crosses.
        if (_cutEdges.Length < count)
        {
            _cutEdges = new CutEdge[_points.Length];
            _cutReached = new int[_points.Length];
        }
        int edges = 0;
        var prev = _points[count - 1];
        for (int i = 0; i < count; i++)
        {
            var next = _points[i];
            if (prev.Y != next.Y && Math.Max(prev.Y, next.Y) > 0 && Math.Min(prev.Y, next.Y) < Target.Height)
                _cutEdges[edges++] = new(Math.Min(prev.Y, next.Y), Math.Max(prev.Y, next.Y), prev.X, prev.Y, (double)next.X - prev.X, (double)next.Y - prev.Y);
            prev = next;
        }
        _cutEdges.AsSpan(0, edges).Sort((a, b) => a.Top.CompareTo(b.Top));
        int waiting = 0, reached = 0;

        int end = (int)MathF.Ceiling(Math.Min(Target.Height, bottom));
        var pixels = Target.Colors;
        var depths = Target.Depth;
        for (int y = (int)Math.Max(0, top); y < end; ++y)
        {
            float lo = Math.Max(y, top), hi = Math.Min(y + 1, bottom), step = (hi - lo) / samples;
            int first = width, last = 0;
            for (int sy = 0; sy < samples; ++sy)
            {
                float scan = lo + (sy + .5f) * step;
                int events = 0;
                while (waiting < edges && _cutEdges[waiting].Top <= scan) _cutReached[reached++] = waiting++;
                for (int i = 0; i < reached;)
                {
                    ref readonly var edge = ref _cutEdges[_cutReached[i]];
                    if (edge.Bottom <= scan)
                    {
                        _cutReached[i] = _cutReached[--reached];
                        continue;
                    }
                    double t = (scan - edge.Y) / edge.Height;
                    _crossings[events++] = (float)(edge.X + t * edge.Width);
                    i++;
                }
                if (events > 2) _crossings.AsSpan(0, events).Sort();
                else if (events == 2 && _crossings[0] > _crossings[1])
                    (_crossings[0], _crossings[1]) = (_crossings[1], _crossings[0]);
                for (int i = 0; i + 1 < events; i += 2)
                {
                    float a = Math.Max(0, _crossings[i]), b = Math.Min(width, _crossings[i + 1]);
                    if (a >= b) continue;
                    first = Math.Min(first, (int)a);
                    last = Math.Max(last, (int)MathF.Ceiling(b));
                    Event(a, step);
                    Event(b, -step);
                }
            }
            if (first >= last) continue;
            // Integrate all intervals once, so two edges in one pixel blend only once.
            float coverage = 0;
            var changes = MemoryMarshal.Cast<float, int>(_cutDeltas.AsSpan(0, last));
            for (int x = first; x < last;)
            {
                coverage += _cutDeltas[x];
                // The coverage stays the same up to the next change.
                int start = x++;
                if (x < last && changes[x] == 0)
                {
                    int next = changes[x..].IndexOfAnyExcept(0);
                    x = next < 0 ? last : x + next;
                }
                if (coverage <= 0) continue;
                int at = y * width + start, length = x - start;
                if (depth is { } d && coverage >= .5f) depths.Slice(at, length).Fill(d);
                Paint(pixels.Slice(at, length), color, Math.Min(1, coverage));
            }
            _cutDeltas.AsSpan(first, last - first + 1).Clear();
        }

        void Event(float edge, float weight)
        {
            int x = (int)edge;
            float f = edge - x;
            _cutDeltas[x] += weight * (1 - f);
            if (f > 0) _cutDeltas[x + 1] += weight * f;
        }
    }
}
