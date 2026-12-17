using System.Numerics;
using Duxel.Core;

namespace Duxel.Game;

public sealed partial class FilmCanvas
{
    private readonly FilmPath _arc = new();

    /// <summary>Stroke a circular arc, in radians clockwise from the right. Negative sweeps reverse direction.</summary>
    public void Arc(Vector2 center, float radius, float start, float sweep, float thickness, UiColor color)
    {
        if (!(radius > 0 && float.IsFinite(radius) && float.IsFinite(start) &&
              Math.Abs(sweep) <= MathF.Tau && thickness > 0 && float.IsFinite(thickness)))
            throw new ArgumentException("Provide a positive radius and stroke, and at most one revolution.");
        if (sweep == 0) return;
        if (Math.Abs(sweep) == MathF.Tau)
        {
            Ellipse(center, new(radius + thickness * .5f), color, thickness);
            return;
        }

        float scale = Math.Max(new Vector2(Transform.M11, Transform.M12).Length(),
                               new Vector2(Transform.M21, Transform.M22).Length());
        // The sagitta of a chord stays below one quarter of a pixel at ordinary film sizes.
        int count = (int)Math.Clamp(MathF.Ceiling(Math.Abs(sweep) * MathF.Sqrt(radius * scale * .5f)), 1, 4096);
        Vector2 At(float angle) => center + radius * new Vector2(MathF.Cos(angle), MathF.Sin(angle));
        _arc.MoveTo(At(start));
        for (int i = 1; i <= count; ++i) _arc.LineTo(At(start + sweep * ((float)i / count)));
        Stroke(_arc, thickness, color);
    }

    /// <summary>Rounded gradient bar, centered on the origin. Reveal advances from its left edge.</summary>
    public void Bar(Vector2 size, float corner, UiColor top, UiColor bottom, float reveal = 1)
    {
        if (!(size.X > 0 && size.Y > 0 && float.IsFinite(size.X + size.Y) &&
            corner >= 0 && corner <= Math.Min(size.X, size.Y) * .5f && reveal is >= 0 and <= 1))
            throw new ArgumentException("Invalid bar, corner or reveal.");
        if (reveal == 0) return;
        Vector2 start = size * -.5f, end = start + new Vector2(size.X * reveal, size.Y);
        float r = Math.Min(corner, size.X * reveal * .5f);
        if (r == 0)
        {
            Fill([start, new(end.X, start.Y), end, new(start.X, end.Y)], start, new(start.X, end.Y), top, bottom);
            return;
        }
        const int pieces = 12;
        Span<Vector2> outline = stackalloc Vector2[4 * (pieces + 1)];
        int index = 0;
        for (int k = 0; k < 4; ++k)
        {
            Vector2 center = new(k is 0 or 3 ? end.X - r : start.X + r, k < 2 ? end.Y - r : start.Y + r);
            for (int j = 0; j <= pieces; ++j)
            {
                float a = (k + (float)j / pieces) * (MathF.PI / 2);
                outline[index++] = center + r * new Vector2(MathF.Cos(a), MathF.Sin(a));
            }
        }
        Fill(outline, start, new(start.X, end.Y), top, bottom);
    }

    /// <summary>Keep the arrowhead on the moving endpoint, including while drawing short arrows.</summary>
    public void Arrow(Vector2 from, Vector2 to, float thickness, float headLength, UiColor color, bool openHead = false)
    {
        if (!(headLength > 0 && thickness > 0 && float.IsFinite(headLength + thickness)))
            throw new ArgumentException("Use a positive head length and stroke.");
        float d = Vector2.Distance(from, to);
        if (d < .0001f) return;
        Vector2 u = (to - from) / d;
        float length = Math.Min(d, headLength);
        Vector2 v = new(-u.Y, u.X);
        Vector2 end = to - u * length;
        Vector2 tip = v * (.55f * length);
        if (openHead)
        {
            float width = Math.Min(thickness, .8f * length);
            Line(from, to, width, color);
            Line(end + tip, to, width, color);
            Line(end - tip, to, width, color);
            return;
        }
        Vector2 half = v * (.5f * Math.Min(thickness, .8f * length));
        if (d <= length) Fill([end + tip, to, end - tip], color);
        else Fill([from + half, end + half, end + tip, to, end - tip, end - half, from - half], color);
    }
}

/// <summary>Normalized position and opacity for a vertical color overlay, e.g. behind captions.</summary>
public readonly record struct FilmShadeStop(float Y, float Opacity);

/// <summary>Protect an illustration from the title and caption shade. All four boundaries
/// are normalized film heights. Opacity falls and rises with a smoothstep at the two margins.</summary>
public sealed record FilmShadeWindow(float Start, float ClearStart, float ClearEnd, float End)
{
    internal void Validate()
    {
        if (!(Start >= 0 && Start < ClearStart && ClearStart <= ClearEnd && ClearEnd < End && End <= 1))
            throw new ArgumentException("Use ordered shade window boundaries in [0, 1] and nonzero feather widths.");
    }

    internal float ShadeFraction(float y)
    {
        float a = Math.Clamp(MathF.Min((y - Start) / (ClearStart - Start), (End - y) / (End - ClearEnd)), 0, 1);
        return 1 - (a * a * (3 - 2 * a));
    }
}

public sealed class FilmShade
{
    private readonly UiColor[] _colors;
    private readonly int _width;

    public FilmShade(FilmFormat format, UiColor color, ReadOnlySpan<FilmShadeStop> stops)
        : this(format, color, stops, null) { }

    public FilmShade(FilmFormat format, UiColor color, ReadOnlySpan<FilmShadeStop> stops, FilmShadeWindow? window)
    {
        window?.Validate();
        if (stops.Length < 2 || stops[0].Y != 0 || stops[^1].Y != 1)
            throw new ArgumentException("Shade stops must cover [0, 1].", nameof(stops));
        for (int i = 0; i < stops.Length; ++i)
            if (!(stops[i].Opacity is >= 0 and <= 1 && (i == 0 || stops[i].Y > stops[i - 1].Y)))
                throw new ArgumentException("Use increasing heights with opacity between zero and one.", nameof(stops));
        _width = format.Width;
        _colors = new UiColor[format.Height];
        for (int y = 0, i = 1; y < _colors.Length; ++y)
        {
            float pos = (y + .5f) / _colors.Length;
            while (stops[i].Y < pos) ++i;
            var a = stops[i - 1];
            var b = stops[i];
            var opacity = float.Lerp(a.Opacity, b.Opacity, (pos - a.Y) / (b.Y - a.Y));
            if (window != null) opacity *= window.ShadeFraction(pos);
            _colors[y] = new((color.Rgba & 0xffffff) | (uint)MathF.Round(opacity * (color.Rgba >> 24)) << 24);
        }
    }

    public void Draw(UiOffscreenSurface target)
    {
        if (target.Width != _width || target.Height != _colors.Length)
            throw new ArgumentException("Mismatched shade target.", nameof(target));
        var pixels = target.Colors;
        for (int y = 0; y < _colors.Length; ++y)
        {
            var color = _colors[y];
            if (color.Rgba >> 24 == 0) continue;
            foreach (ref var pixel in pixels.Slice(y * _width, _width)) FilmCanvas.Paint(ref pixel, color, 1);
        }
    }
}
