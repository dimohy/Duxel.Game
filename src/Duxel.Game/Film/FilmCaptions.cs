using System.Globalization;
using System.Text;
using Duxel.Core;

namespace Duxel.Game;

public enum FilmCaptionCurve { Smooth, Linear, EaseOutCubic }

public sealed record FilmCaption(int Start, int End, string Text, string Accent = "", string Reference = "",
    int FadeOutFrames = 0)
{
    public float? FontSize { get; init; }
    public bool Focus { get; init; }
    public int? BaselineSpacing { get; init; }
    public int OffsetY { get; init; }
    /// <summary>Optional entrance. Vertical travel in pixels decays smoothly to zero.</summary>
    public int FadeInFrames { get; init; }
    public int RisePixels { get; init; }
    /// <summary>When supplied, the first and last entrance frames sample both endpoints exactly.</summary>
    public float? InitialOpacity { get; init; }
    public FilmCaptionCurve FadeInCurve { get; init; }
}

/// <summary>Positions and sizes are in physical frame pixels. CenterY is the center of the complete text block.</summary>
public sealed record FilmCaptionStyle(string FontPath, float FontSize, int CenterY, int SideMargin)
{
    /// <summary>Optional horizontal anchor for side-by-side diagram labels.</summary>
    public int? CenterX { get; init; }
    /// <summary>Additional pixels between shaped text clusters, shared by wrapping and rasterization.</summary>
    public float LetterSpacing { get; init; }
    public UiColor FocusColor { get; init; } = new(255, 208, 131);
    public UiColor FocusAccent { get; init; } = new(255, 251, 234);
    public string? FallbackFontPath { get; init; }
    public string? ReferenceFontPath { get; init; }
    public float? ReferenceFontSize { get; init; }
    public UiColor Color { get; init; } = new(255, 253, 243);
    public UiColor Accent { get; init; } = new(255, 221, 150);
    public UiColor Shadow { get; init; } = new(8, 13, 32, 205);
    public int LineGap { get; init; } = 4;
    public int ShadowRadius { get; init; } = 3;
    /// <summary>Soft shadow under the outline. Zero disables the blur.</summary>
    public int ShadowBlur { get; init; }
    /// <summary>Fractional outward expansion of the ink, up to one physical pixel for fine strokes.</summary>
    public float Stroke { get; init; }
    /// <summary>When set, centers the body baselines on CenterY. A reference follows the last body line.</summary>
    public int? BaselineSpacing { get; init; }
}

/// <summary>Prepare all glyph masks, breaks and positions before the first frame. The same lines drive SubRip and overlay.</summary>
public sealed class FilmCaptions
{
    private sealed record Line(string Text, int Left, int Width, int Height, byte[] Ink, byte[] Halo, int AccentStart, int AccentEnd, int Baseline);
    private sealed record Cue(FilmCaption Caption, Line[] Lines, int[] Tops);
    private readonly Cue[] _cues;
    private readonly FilmCaptionStyle _style;
    public FilmFormat Format { get; }
    public int Count => _cues.Length;

    public FilmCaptions(FilmFormat format, IPlatformTextBackend backend, FilmCaptionStyle style,
        ReadOnlySpan<FilmCaption> captions)
    {
        ArgumentNullException.ThrowIfNull(format);
        ArgumentNullException.ThrowIfNull(backend);
        ArgumentNullException.ThrowIfNull(style);
        if (backend is not IPlatformTextGlyphCoverageBackend coverage || backend is not IPlatformTextLayoutBackend layout)
            throw new NotSupportedException("The text backend must support glyph coverage and layout.");
        if (!File.Exists(style.FontPath)) throw new FileNotFoundException("Missing caption font.", style.FontPath);
        if (style.FallbackFontPath is {} font && !File.Exists(font)) throw new FileNotFoundException("Missing fallback font.", font);
        if (style.ReferenceFontPath is {} reference && !File.Exists(reference))
            throw new FileNotFoundException("Missing reference font.", reference);
        if (!(style.FontSize > 0 && style.FontSize <= format.Height) || style.SideMargin < 0 ||
            style.ReferenceFontSize is float size && !(size > 0 && size <= format.Height) ||
            style.BaselineSpacing is int spacing && (spacing < 1 || spacing > format.Height) ||
            style.SideMargin > format.Width / 2 || style.LineGap < 0 || style.LineGap > format.Height ||
            style.ShadowRadius is < 0 or > 32 || style.ShadowBlur is < 0 or > 32 || !(style.Stroke is >= 0 and <= 1) ||
            (uint)style.CenterY >= (uint)format.Height ||
            style.CenterX is int anchorX && (uint)anchorX >= (uint)format.Width ||
            !float.IsFinite(style.LetterSpacing) || Math.Abs(style.LetterSpacing) > style.FontSize)
            throw new ArgumentOutOfRangeException(nameof(style));
        int available = style.CenterX is int anchor ? 2 * Math.Min(anchor, format.Width - anchor) : format.Width;
        int width = available - 2 * (style.SideMargin + Padding(style));
        if (width < 1) throw new ArgumentException("No space left for captions.", nameof(style));
        Format = format;
        _style = style;
        _cues = new Cue[captions.Length];
        for (int i = 0; i < captions.Length; ++i)
        {
            var cue = captions[i];
            ArgumentNullException.ThrowIfNull(cue);
            if (cue.End > format.Frames || cue.Start < (i > 0 ? captions[i - 1].End : 0) || cue.Start >= cue.End ||
                cue.BaselineSpacing is int stride && (stride < 1 || stride > format.Height) ||
                cue.OffsetY < -format.Height || cue.OffsetY > format.Height ||
                cue.FadeOutFrames < 0 || cue.FadeOutFrames > cue.End - cue.Start ||
                cue.FadeInFrames < 0 || cue.FadeInFrames > cue.End - cue.Start - cue.FadeOutFrames ||
                !Enum.IsDefined(cue.FadeInCurve) ||
                cue.InitialOpacity is float alpha && (!(alpha is >= 0 and <= 1) || cue.FadeInFrames < 2) ||
                cue.RisePixels < 0 || cue.RisePixels > format.Height || cue.RisePixels > 0 && cue.FadeInFrames < 2)
                throw new ArgumentException($"Invalid or overlapping caption {i}.", nameof(captions));
            ArgumentException.ThrowIfNullOrWhiteSpace(cue.Text);
            var text = cue.Text.ReplaceLineEndings("\n");
            if (!string.IsNullOrEmpty(cue.Accent) && !text.Contains(cue.Accent, StringComparison.Ordinal))
                throw new ArgumentException($"Accent not found in caption {i}.", nameof(captions));
            List<Line> lines = [];
            var bodySize = cue.FontSize ?? style.FontSize;
            if (!(bodySize > 0 && bodySize <= format.Height))
                throw new ArgumentOutOfRangeException(nameof(captions), $"Invalid font size in caption {i}.");
            foreach (var line in text.Split('\n')) Prepare(line, style.FontPath, bodySize, cue.Accent);
            int bodyLines = lines.Count;
            if (!string.IsNullOrWhiteSpace(cue.Reference))
                Prepare(cue.Reference, style.ReferenceFontPath ?? style.FontPath, style.ReferenceFontSize ?? bodySize * .62f, cue.Reference);

            int gap = style.LineGap - 6 * style.ShadowBlur;
            int height = checked(lines.Sum(l => l.Height) + gap * (lines.Count - 1));
            int top = style.CenterY - height / 2;
            int[] tops = new int[lines.Count];
            for (int j = 0; j < lines.Count; ++j)
            {
                var line = lines[j];
                int y = (cue.BaselineSpacing ?? style.BaselineSpacing) is int step
                    ? checked(style.CenterY - (bodyLines - 1) * step / 2 + j * step - line.Baseline)
                    : top;
                y = checked(y + cue.OffsetY);
                if (y < 0 || y > format.Height - line.Height - cue.RisePixels)
                    throw new ArgumentException($"Caption {i} exceeds the frame vertically.", nameof(captions));
                tops[j] = y;
                top += line.Height + gap;
            }
            _cues[i] = new(cue, lines.ToArray(), tops);

            void Prepare(string line, string path, float size, string? accent)
            {
                if (string.IsNullOrWhiteSpace(line) || line.Any(char.IsControl))
                    throw new ArgumentException($"Empty line or control character in caption {i}.");
                foreach (var rune in line.EnumerateRunes())
                    if (!Rune.IsWhiteSpace(rune) && !coverage.ContainsGlyph(path, style.FallbackFontPath, size, rune))
                        throw new InvalidDataException($"No glyph for {rune} in caption {i}.");

                PlatformTextLayoutResult Measure(string s) =>
                    layout.TryLayout(new(path, style.FallbackFontPath, s, size) { LetterSpacing = style.LetterSpacing }, out var result)
                        ? result : throw new InvalidDataException($"Cannot measure caption {i}.");
                while (line.Length > 0)
                {
                    int end = line.Length;
                    if (Measure(line).Width > width)
                    {
                        var breaks = StringInfo.ParseCombiningCharacters(line);
                        int lo = 0, hi = breaks.Length;
                        while (hi - lo > 1)
                        {
                            int mid = (lo + hi) / 2;
                            if (Measure(line[..breaks[mid]]).Width <= width) lo = mid;
                            else hi = mid;
                        }
                        end = breaks[lo];
                        if (end == 0) throw new ArgumentException($"A glyph in caption {i} exceeds the available width.");
                        int space = line.LastIndexOf(' ', end);
                        if (space > 0) end = space;
                    }
                    var segment = line[..end].TrimEnd();
                    int index = string.IsNullOrEmpty(accent) ? -1 : line.IndexOf(accent, StringComparison.Ordinal);
                    if (index >= 0 && index < segment.Length && index + accent!.Length > segment.Length)
                    {
                        if (index == 0) throw new ArgumentException($"The accent in caption {i} needs its own line or a smaller font.");
                        end = index;
                        segment = line[..end].TrimEnd();
                        index = -1;
                    }
                    if (index >= segment.Length) index = -1;
                    float start = index <= 0 ? 0 : Measure(segment[..index]).Advance;
                    float finish = index < 0 ? 0 : index + accent!.Length == segment.Length
                        ? int.MaxValue / 2 : Measure(segment[..(index + accent.Length)]).Advance;
                    lines.Add(Raster(backend, path, segment, size, start, finish, width, Measure(segment)));
                    line = line[end..].TrimStart();
                }
            }
        }
    }

    private Line Raster(IPlatformTextBackend backend, string path, string text, float size, float start, float end, int maxWidth,
        PlatformTextLayoutResult metrics)
    {
        int r = _style.ShadowRadius;
        int pad = Padding(_style);
        int w = metrics.Width + 2 * pad;
        int h = metrics.Height + 2 * pad;
        if (metrics.Width < 1 || metrics.Width > maxWidth || metrics.Height < 1 || h > Format.Height)
            throw new InvalidDataException($"Invalid caption bounds for '{text}'.");
        int extent = _style.CenterX is int anchor ? 2 * anchor : Format.Width;
        int left = (extent - w) / 2;
        int baseline = (int)MathF.Round(metrics.Baseline) + pad;
        float originX = pad - metrics.OriginX;
        var ink = new byte[checked(w * h)];
        if (_style.Stroke > 0 && backend is IPlatformVectorTextBackend vector)
        {
            var mesh = vector.CreateTextMesh(new(path, _style.FallbackFontPath, text, size)
            {
                OutlineOnly = true, LetterSpacing = _style.LetterSpacing
            });
            // Center the shaped advance, not the rounded pixel buffer. Keep the fractional
            // bearing in the outline and place its baseline at the exact requested pixel.
            float textX = (extent - metrics.Advance) * .5f;
            left = (int)MathF.Floor(textX - originX);
            if ((uint)left > (uint)(Format.Width - w))
                throw new InvalidDataException($"Centered text overhangs the frame: '{text}'.");
            originX = textX - left;
            UiTextCoverage.Rasterize(mesh, new(originX, baseline - mesh.Baseline),
                w, h, ink, _style.Stroke);
        }
        else
        {
            if (!backend.TryRasterize(new(path, _style.FallbackFontPath, text, size)
                { LetterSpacing = _style.LetterSpacing }, out var raster))
                throw new InvalidDataException($"Cannot rasterize '{text}'.");
            using var owner = raster.PixelOwner;
            var data = raster.RgbaPixels.Span;
            if (raster.Width != metrics.Width || raster.Height != metrics.Height ||
                data.Length < checked(4 * raster.Width * raster.Height))
                throw new InvalidDataException($"Raster and layout disagree for '{text}'.");
            for (int y = 0; y < raster.Height; y++)
            for (int x = 0; x < raster.Width; x++)
                ink[(y + pad) * w + x + pad] = data[(y * raster.Width + x) * 4 + 3];
            if (_style.Stroke > 0)
            {
                var original = (byte[])ink.Clone();
                for (int p = 0; p < original.Length; ++p)
                {
                    int value = original[p];
                    if (p >= w) value = Math.Max(value, original[p - w]);
                    if (p < original.Length - w) value = Math.Max(value, original[p + w]);
                    if (p % w > 0) value = Math.Max(value, original[p - 1]);
                    if (p % w < w - 1) value = Math.Max(value, original[p + 1]);
                    ink[p] = (byte)MathF.Round(float.Lerp(original[p], value, _style.Stroke));
                }
            }
        }
        if (ink.AsSpan().IndexOfAnyExcept((byte)0) < 0) throw new InvalidDataException($"Empty raster for '{text}'.");
        var halo = new byte[ink.Length];
        if (r > 0)
        {
            // Separable dilation behind strokes. Both passes are paid once, not once per output frame.
            var temp = new byte[ink.Length];
            for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int p = y * w + x;
                for (int dx = Math.Max(-x, -r); dx <= Math.Min(w - 1 - x, r); ++dx)
                    temp[p] = Math.Max(temp[p], ink[p + dx]);
            }
            for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int p = y * w + x;
                for (int dy = Math.Max(-y, -r); dy <= Math.Min(h - 1 - y, r); ++dy)
                    halo[p] = Math.Max(halo[p], temp[p + dy * w]);
            }
        }
        if (_style.ShadowBlur > 0)
            SoftShadow(ink, halo, w, h, _style.ShadowBlur);
        return new(text, left, w, h, ink, halo, (int)MathF.Round(start + originX),
            (int)MathF.Round(end + originX), baseline);
    }

    private static int Padding(FilmCaptionStyle style) =>
        style.ShadowRadius + 3 * style.ShadowBlur + (style.Stroke > 0 ? 1 : 0);

    private static void SoftShadow(byte[] ink, byte[] halo, int width, int height, int blur)
    {
        // Three box filters approximate a Gaussian. The mask has a transparent border of 3 * blur.
        var scratch = new byte[ink.Length];
        var alpha = (byte[])ink.Clone();
        for (int pass = 0; pass < 3; pass++)
        {
            for (int y = 0; y < height; y++) Filter(alpha, scratch, y * width, 1, width);
            for (int x = 0; x < width; x++) Filter(scratch, alpha, x, width, height);
        }
        for (int p = 0; p < alpha.Length; ++p)
            halo[p] = (byte)(halo[p] + (255 - halo[p]) * alpha[p] / 255);

        void Filter(byte[] src, byte[] dst, int index, int stride, int size)
        {
            int sum = 0;
            for (int i = 0; i < blur; i++) sum += src[index + i * stride];
            for (int i = 0; i < size; i++, index += stride)
            {
                if (i + blur < size) sum += src[index + blur * stride];
                dst[index] = (byte)((sum + blur) / (2 * blur + 1));
                if (i >= blur) sum -= src[index - blur * stride];
            }
        }
    }

    private Cue? Find(int frame)
    {
        if ((uint)frame >= (uint)Format.Frames) throw new ArgumentOutOfRangeException(nameof(frame));
        int lo = 0, hi = _cues.Length;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (_cues[mid].Caption.End <= frame) lo = mid + 1;
            else hi = mid;
        }
        return lo == _cues.Length || _cues[lo].Caption.Start > frame ? null : _cues[lo];
    }

    /// <summary>Consult the active dialogue cue to coordinate independently timed labels.</summary>
    public bool IsFocus(int frame) => Find(frame)?.Caption.Focus == true;

    public void Draw(UiOffscreenSurface target, int frame) => Draw(target, frame, 1);

    public void Draw(UiOffscreenSurface target, int frame, float opacity)
    {
        if (target.Width != Format.Width || target.Height != Format.Height)
            throw new ArgumentException("Mismatched caption target.", nameof(target));
        if (!(opacity >= 0 && opacity <= 1)) throw new ArgumentOutOfRangeException(nameof(opacity));
        if (Find(frame) is not { } cue || opacity == 0) return;
        var body = cue.Caption.Focus ? _style.FocusColor : _style.Color;
        var accent = cue.Caption.Focus ? _style.FocusAccent : _style.Accent;
        float fade = cue.Caption.FadeOutFrames == 0 ? 1 :
            Math.Min(1, (float)(cue.Caption.End - frame) / cue.Caption.FadeOutFrames);
        var pixels = target.Colors;
        if (cue.Caption.FadeOutFrames > 0) fade *= fade * (3 - 2 * fade);
        int rise = 0;
        if (cue.Caption.FadeInFrames > 0 && frame - cue.Caption.Start < cue.Caption.FadeInFrames)
        {
            var c = cue.Caption;
            float t = c.InitialOpacity.HasValue
                ? (frame - c.Start) / (float)(c.FadeInFrames - 1)
                : (frame - c.Start + 1) / (float)c.FadeInFrames;
            float progress = c.FadeInCurve switch
            {
                FilmCaptionCurve.Linear => t,
                FilmCaptionCurve.EaseOutCubic => 1 - (1 - t) * (1 - t) * (1 - t),
                _ => t * t * (3 - 2 * t)
            };
            fade = float.Lerp(c.InitialOpacity ?? 0, 1, progress);
            rise = (int)MathF.Round((1 - progress) * c.RisePixels);
        }
        fade *= opacity;
        for (int i = 0; i < cue.Lines.Length; ++i)
        {
            var line = cue.Lines[i];
            int y = cue.Tops[i] + rise;
            int left = line.Left;
            for (int row = 0; row < line.Height; row++)
            for (int x = 0; x < line.Width; x++)
            {
                int p = row * line.Width + x;
                if ((line.Halo[p] | line.Ink[p]) == 0) continue;
                int dst = (y + row) * target.Width + left + x;
                if (line.Halo[p] != 0) FilmCanvas.Paint(ref pixels[dst], _style.Shadow, line.Halo[p] * fade / 255);
                if (line.Ink[p] != 0)
                    FilmCanvas.Paint(ref pixels[dst], x >= line.AccentStart && x < line.AccentEnd ? accent : body,
                        line.Ink[p] * fade / 255);
            }
        }
    }

    public void SaveSrt(string path, int start = 0, int? count = null)
    {
        int length = count ?? Format.Frames - start;
        Format.CheckRange(start, length);
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        using var writer = new StreamWriter(file, new UTF8Encoding(false)) { NewLine = "\r\n" };
        string Stamp(int index)
        {
            long ms = ((long)(index - start) * 1000 + Format.FrameRate / 2) / Format.FrameRate;
            return FormattableString.Invariant($"{ms / 3600000:00}:{ms / 60000 % 60:00}:{ms / 1000 % 60:00},{ms % 1000:000}");
        }
        int number = 0;
        foreach (var cue in _cues)
        {
            if (cue.Caption.End <= start || cue.Caption.Start >= start + length) continue;
            writer.WriteLine(++number);
            writer.WriteLine($"{Stamp(Math.Max(start, cue.Caption.Start))} --> {Stamp(Math.Min(start + length, cue.Caption.End))}");
            foreach (var line in cue.Lines) writer.WriteLine(line.Text);
            writer.WriteLine();
        }
    }
}
