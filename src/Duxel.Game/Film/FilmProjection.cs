using System.Numerics;
using Duxel.Core;

namespace Duxel.Game;

/// <summary>Screen positions of the four corners of a flat display. Clockwise, beginning at top left.</summary>
public readonly record struct FilmQuad(Vector2 A, Vector2 B, Vector2 C, Vector2 D)
{
    public static FilmQuad Lerp(FilmQuad from, FilmQuad to, float t) => new(
        Vector2.Lerp(from.A, to.A, t), Vector2.Lerp(from.B, to.B, t),
        Vector2.Lerp(from.C, to.C, t), Vector2.Lerp(from.D, to.D, t));

    private static float Cross(Vector2 x, Vector2 y) => x.X * y.Y - x.Y * y.X;

    /// <summary>Check the whole linear transition. Each signed corner area is a quadratic in time.</summary>
    public bool CanInterpolateTo(FilmQuad to)
    {
        Span<Vector2> a = [A, B, C, D], b = [to.A, to.B, to.C, to.D];
        for (int i = 0; i < 4; i++)
        {
            if (!(a[i].LengthSquared() <= 1e10f && b[i].LengthSquared() <= 1e10f)) return false;
            int j = (i + 1) % 4, k = (i + 2) % 4;
            Vector2 u = a[j] - a[i], v = a[k] - a[j], s = b[j] - b[i], t = b[k] - b[j];
            if (Cross(u, v) < .01f || Cross(s, t) < .01f) return false;
            Vector2 du = s - u, dv = t - v;
            float q = Cross(du, dv), l = Cross(u, dv) + Cross(du, v);
            if (q > 0 && l < 0 && -l < 2 * q)
            {
                float f = -l / (2 * q);
                if (Cross(u + f * du, v + f * dv) < .01f) return false;
            }
        }
        return true;
    }

    /// <summary>Project straight-alpha display pixels without an affine seam across the diagonal.</summary>
    public void Draw(UiOffscreenSurface source, UiOffscreenSurface target, float opacity = 1)
    {
        if (ReferenceEquals(source, target) || !(opacity is >= 0 and <= 1) || !CanInterpolateTo(this))
            throw new ArgumentException("Use different surfaces, a convex clockwise quad and unit opacity.");
        if (opacity == 0) return;
        Vector2 l = Vector2.Min(Vector2.Min(A, B), Vector2.Min(C, D));
        Vector2 r = Vector2.Max(Vector2.Max(A, B), Vector2.Max(C, D));
        int x0 = (int)Math.Clamp(l.X, 0, target.Width), y0 = (int)Math.Clamp(l.Y, 0, target.Height);
        int x1 = (int)Math.Clamp(MathF.Ceiling(r.X), 0, target.Width), y1 = (int)Math.Clamp(MathF.Ceiling(r.Y), 0, target.Height);
        // The unit square maps to A + (u * e + v * f) / (1 + g * u + h * v).
        Vector2 bc = B - C, dc = D - C, shift = (A - B) + (C - D);
        float det = Cross(bc, dc), g = Cross(shift, dc) / det, h = Cross(bc, shift) / det;
        Vector2 e = (B - A) * (1 + g), f = (D - A) * (1 + h);
        float inv = 1 / Cross(e, f);
        var src = source.Colors;
        var dst = target.Colors;
        int width = source.Width, height = source.Height;
        for (int y = y0; y < y1; ++y)
        for (int x = x0; x < x1; ++x)
        {
            Vector2 p = new Vector2(x + .5f, y + .5f) - A;
            float u0 = Cross(p, f) * inv, v0 = Cross(e, p) * inv;
            float w = 1 - g * u0 - h * v0;
            if (!(w > 0 && u0 >= 0 && v0 >= 0 && u0 < w && v0 < w)) continue;
            float u = Math.Max(0, u0 / w * width - .5f);
            float v = Math.Max(0, v0 / w * height - .5f);
            int i = (int)u, j = (int)v, next = Math.Min(width - 1, i + 1);
            int top = width * j, bottom = width * Math.Min(height - 1, j + 1);
            var a = src[top + i];
            var b = src[top + next];
            var c = src[bottom + i];
            var d = src[bottom + next];
            if ((a.Rgba | b.Rgba | c.Rgba | d.Rgba) >> 24 == 0) continue;
            // Interpolate premultiplied colors so a transparent neighbor cannot darken the type.
            var value = Vector4.Lerp(Vector4.Lerp(Mul(a), Mul(b), u - i),
                Vector4.Lerp(Mul(c), Mul(d), u - i), v - j);
            float coverage = value.W;
            if (coverage <= 0) continue;
            value /= coverage;
            FilmCanvas.Paint(ref dst[y * target.Width + x], UiOffscreenSurface.Pack(value), coverage * opacity);
        }
        static Vector4 Mul(UiColor c)
        {
            var a = UiOffscreenSurface.Unpack(c);
            return new(a.X * a.W, a.Y * a.W, a.Z * a.W, a.W);
        }
    }
}
