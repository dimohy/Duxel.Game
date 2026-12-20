using System.Numerics;
using Duxel.Core;

namespace Duxel.Game;

public sealed partial class FilmCanvas
{
    private float[] _cutDeltas = [];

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
        int end = (int)MathF.Ceiling(Math.Min(Target.Height, bottom));
        var pixels = Target.Colors;
        var depths = Target.Depth;
        bool solid = color.Rgba >> 24 == 255;
        for (int y = (int)Math.Max(0, top); y < end; ++y)
        {
            float lo = Math.Max(y, top), hi = Math.Min(y + 1, bottom), step = (hi - lo) / samples;
            int first = width, last = 0;
            for (int sy = 0; sy < samples; ++sy)
            {
                float scan = lo + (sy + .5f) * step;
                int events = 0;
                var prev = _points[count - 1];
                for (int i = 0; i < count; ++i)
                {
                    var next = _points[i];
                    if ((prev.Y > scan) != (next.Y > scan))
                    {
                        double t = ((double)scan - prev.Y) / ((double)next.Y - prev.Y);
                        _crossings[events++] = (float)(prev.X + t * ((double)next.X - prev.X));
                    }
                    prev = next;
                }
                _crossings.AsSpan(0, events).Sort();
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
            int row = y * width;
            for (int x = first; x < last; ++x)
            {
                coverage += _cutDeltas[x];
                if (coverage <= 0) continue;
                if (depth is { } d && coverage >= .5f) depths[row + x] = d;
                if (solid && coverage >= .99999f) pixels[row + x] = color;
                else Paint(ref pixels[row + x], color, Math.Min(1, coverage));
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
