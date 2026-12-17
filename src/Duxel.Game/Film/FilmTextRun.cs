using System.Numerics;
using System.Text;
using Duxel.Core;

namespace Duxel.Game;

/// <summary>One shaped line that can follow an animated object. Position is the center of the
/// typographic advance on the baseline, in target pixels. Keep the run for the entire shot.</summary>
public sealed class FilmTextRun
{
    private readonly PlatformTextMeshResult _mesh;
    private readonly int _width, _height;
    private readonly Vector2 _origin;
    private readonly float _expansion;
    private readonly byte[] _ink;
    private Vector2 _phase = new(-1);
    private readonly Dictionary<byte,byte[]> _tables = [];
    public float Advance { get; }
    /// <summary>Precompensate antialiasing for display-space blending against a contrasting background.</summary>
    public bool CorrectSrgb { get; init; }

    public FilmTextRun(IPlatformTextBackend backend, string fontPath, string text, float size,
        float stroke = 0, float letterSpacing = 0, string? fallbackFontPath = null)
    {
        ArgumentNullException.ThrowIfNull(backend);
        ArgumentException.ThrowIfNullOrWhiteSpace(fontPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        if (!float.IsFinite(size) || size <= 0) throw new ArgumentOutOfRangeException(nameof(size));
        if (!float.IsFinite(letterSpacing) || Math.Abs(letterSpacing) > size)
            throw new ArgumentOutOfRangeException(nameof(letterSpacing));
        if (!(stroke >= 0 && stroke <= size)) throw new ArgumentOutOfRangeException(nameof(stroke));
        if (text.Any(char.IsControl)) throw new ArgumentException("Expected a single line.", nameof(text));
        if (backend is not IPlatformVectorTextBackend vector || backend is not IPlatformTextLayoutBackend layout ||
            backend is not IPlatformTextGlyphCoverageBackend coverage)
            throw new NotSupportedException("The text backend must supply outlines, text layout and glyph coverage.");
        foreach (var rune in text.EnumerateRunes())
            if (!Rune.IsWhiteSpace(rune) && !coverage.ContainsGlyph(fontPath, fallbackFontPath, size, rune))
                throw new InvalidDataException($"No glyph for {rune}.");
        if (!layout.TryLayout(new(fontPath, fallbackFontPath, text, size) { LetterSpacing = letterSpacing }, out var metrics)
            || metrics.Width <= 0 || metrics.Height <= 0 || !float.IsFinite(metrics.Advance))
            throw new InvalidDataException($"Cannot lay out '{text}'.");
        _mesh = vector.CreateTextMesh(new(fontPath, fallbackFontPath, text, size)
            { LetterSpacing = letterSpacing, OutlineOnly = true });
        int pad = checked(2 + (int)MathF.Ceiling(stroke));
        _width = checked(metrics.Width + 2 * pad);
        _height = checked(metrics.Height + 2 * pad);
        _ink = new byte[checked(_width * _height)];
        Advance = metrics.Advance;
        _expansion = stroke;
        _origin = new(pad - metrics.OriginX, pad + metrics.Baseline - _mesh.Baseline);
    }

    /// <summary>Clip at the viewport. Changes of phase re-evaluate the actual outline instead of filtering a bitmap.</summary>
    public void Draw(UiOffscreenSurface target, Vector2 baseline, UiColor color)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (!float.IsFinite(baseline.X) || !float.IsFinite(baseline.Y))
            throw new ArgumentOutOfRangeException(nameof(baseline));
        float x0 = baseline.X - Advance * .5f - _origin.X;
        float y0 = baseline.Y - _mesh.Baseline - _origin.Y;
        if (x0 <= -_width || x0 >= target.Width || y0 <= -_height || y0 >= target.Height || color.Rgba >> 24 == 0)
            return;
        int left = (int)MathF.Floor(x0), top = (int)MathF.Floor(y0);
        Vector2 phase = new(x0 - left, y0 - top);
        if (_phase != phase)
        {
            var at = _origin + phase;
            UiTextCoverage.Rasterize(_mesh, new(at.X, at.Y), _width, _height, _ink, _expansion);
            if (_ink.AsSpan().IndexOfAnyExcept((byte)0) < 0)
                throw new InvalidDataException("The text run has no visible outlines.");
            _phase = phase;
        }
        byte[]? levels = null;
        if (CorrectSrgb)
        {
            uint rgb = color.Rgba;
            byte light = (byte)MathF.Round(.2126f * (byte)rgb + .7152f * (byte)(rgb >> 8) + .0722f * (byte)(rgb >> 16));
            if (!_tables.TryGetValue(light, out levels))
                _tables.Add(light, levels = UiTextCoverage.CreateSrgbBlendTable(light,(byte)(255-light)));
        }
        int first = Math.Max(0,-left), length = Math.Min(_width, target.Width - left) - first;
        int bottom = Math.Min(_height, target.Height - top);
        for (int y = Math.Max(0,-top); y < bottom; ++y)
        {
            var source = _ink.AsSpan(y * _width + first, length);
            var row = target.Colors.Slice((top + y) * target.Width + left + first, length);
            for (int i = 0; i < row.Length; ++i)
            {
                byte coverage = source[i];
                if (coverage != 0)
                    FilmCanvas.Paint(ref row[i], color, (levels == null ? coverage : levels[coverage]) / 255f);
            }
        }
    }
}