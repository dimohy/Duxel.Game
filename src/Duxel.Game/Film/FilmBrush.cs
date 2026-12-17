using System.Numerics;
using Duxel.Core;
using static System.MathF;

namespace Duxel.Game;

/// <summary>One quadratic brush mark. Taper 1 ends in a point, 0 retains full width.
/// Dryness separates the bristles into streaks that follow the stroke.</summary>
public readonly record struct FilmBrush(UiColor Root, UiColor Tip, float Width, float Taper = 1, float Dryness = 0);

public sealed partial class FilmCanvas
{
    /// <summary>Draw a tapered quadratic arc without allocating a path. The broad end is at 'from'.</summary>
    public void Brush(Vector2 from, Vector2 control, Vector2 to, in FilmBrush brush)
    {
        if (!(brush.Width >= 0 && float.IsFinite(brush.Width) && brush.Taper is >= 0 and <= 1 &&
            brush.Dryness is >= 0 and <= 1)) throw new ArgumentOutOfRangeException(nameof(brush));
        if (brush.Width == 0 || (brush.Root.Rgba | brush.Tip.Rgba) >> 24 == 0) return;
        var a = Vector2.Transform(from, Transform);
        var b = Vector2.Transform(control, Transform);
        var c = Vector2.Transform(to, Transform);
        float radius = brush.Width * .5f * Sqrt(Abs(Transform.GetDeterminant()));
        if (!float.IsFinite(radius + a.LengthSquared() + b.LengthSquared() + c.LengthSquared()))
            throw new ArgumentException("Brush coordinates and transform must be finite.");
        if (radius <= 0) return;
        var curve = a - 2 * b + c;
        int pieces = (int)Math.Clamp(Ceiling(Sqrt(curve.Length() * .85f)), 1, 96);
        var pixels = Target.Colors;
        int w = Target.Width, h = Target.Height;
        Vector2 p = a;
        for (int i = 1; i <= pieces; i++)
        {
            float t = (float)i / pieces;
            var q = a + t * (2 * (b - a) + t * curve);
            var d = q - p;
            bool horizontal = Abs(d.X) >= Abs(d.Y);
            float x = horizontal ? p.X : p.Y;
            float y = horizontal ? p.Y : p.X;
            p = q;
            float length = horizontal ? d.X : d.Y;
            if (Abs(length) < .0001f) continue;
            float slope = (horizontal ? d.Y : d.X) / length;
            float stretch = Sqrt(1 + slope * slope);
            float low = Min(x, x + length), high = Max(x, x + length);
            int along = horizontal ? w : h, across = horizontal ? h : w;
            if (high <= 0 || low >= along) continue;
            int begin = (int)Max(0, Ceiling(low - .5f)), end = (int)Min(along, Ceiling(high - .5f));
            for (int u = begin; u < end; u++)
            {
                float dist = u + .5f - x;
                float progress = (i - 1 + dist / length) / pieces;
                float center = y + slope * dist;
                float size = radius * stretch * (1 - brush.Taper * progress);
                if (center + size + .5f <= 0 || center - size - .5f >= across) continue;
                var color = Lerp(brush.Root, brush.Tip, progress);
                int lo = (int)Max(0, center - size - .5f), hi = (int)Min(across, Ceiling(center + size + .5f));
                for (int v = lo; v < hi; v++)
                {
                    float offset = v + .5f - center;
                    float coverage = Min(Min(1, 2 * size), size + .5f - Abs(offset));
                    if (coverage <= 0) continue;
                    if (brush.Dryness > 0 && radius > 1)
                    {
                        float normal = offset / (size + .5f) * (length < 0 ? -1 : 1) * (horizontal ? 1 : -1);
                        float grain = normal * radius * 2.67f + progress * 1.35f;
                        coverage *= 1 - brush.Dryness * (.5f + .3f * Sin(grain) + .2f * Sin(2.37f * grain));
                    }
                    Paint(ref pixels[horizontal ? v * w + u : u * w + v], color, coverage);
                }
            }
        }
    }
}
