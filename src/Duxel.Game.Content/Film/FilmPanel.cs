using Duxel.Core;

namespace Duxel.Game.Content;

/// <summary>Frame is relative to this scene. Supply TL, TR, BR and BL in destination pixels.</summary>
public sealed record FilmPanelKey(int Frame, float[] Corners, float Opacity = 1)
{
    internal FilmQuad QuadAt(int after, int end)
    {
        if (Corners is not { Length: 8 } || !(Opacity is >= 0 and <= 1) || Frame <= after || Frame >= end)
            throw new InvalidDataException("Supply increasing display keys with four corners inside the shot.");
        var p = Corners;
        FilmQuad quad = new(new(p[0], p[1]), new(p[2], p[3]), new(p[4], p[5]), new(p[6], p[7]));
        if (!quad.CanInterpolateTo(quad))
            throw new InvalidDataException("A display must be a convex clockwise quadrilateral.");
        return quad;
    }
}

/// <summary>A transparent diagram and its text, attached to a moving plane in a shot.
/// Keys, figures and label cues all use the shot clock. Sampling is independent of seek order.</summary>
public sealed record FilmPanel(int Width, int Height, FilmPanelKey[]? Keys, FilmDiagram Diagram)
{
    /// <summary>Optional Blender tracking name. Supply an anchor or explicit keys, never both.</summary>
    public string? Anchor { get; init; }
    public int? End { get; init; }
    public FilmLabelTrack[] Labels { get; init; } = [];

    internal FilmDraw Bind(FilmScene scene, FilmFormat format, FilmDraw? background,
        IReadOnlyDictionary<string, FilmPanelKey[]>? anchors, Func<FilmLabelTrack, FilmFormat, FilmCaptions> prepare)
    {
        int duration = scene.End - scene.Start, end = End ?? duration;
        var keys = Keys;
        if (Anchor != null)
        {
            if (Keys is { Length: > 0 } || anchors == null || !anchors.TryGetValue(Anchor, out var samples))
                throw new InvalidDataException("Use a named anchor from this plate without manual display keys.");
            keys = samples.Where(p => p.Frame >= scene.FirstImage && p.Frame - scene.FirstImage < end)
                .Select(p => p with { Frame = p.Frame - scene.FirstImage }).ToArray();
        }
        if (Width <= 0 || Height <= 0 || (long)Width * Height > 4_194_304 ||
            keys is not { Length: > 0 and <= 16384 } || end <= 0 || end > duration ||
            Labels == null || Diagram == null)
            throw new InvalidDataException("Invalid display size, frame range, diagram, labels or keys.");
        var positions = new (int Frame, FilmQuad Quad, float Alpha)[keys.Length];
        for (int i = 0; i < positions.Length; ++i)
        {
            var key = keys[i] ?? throw new InvalidDataException("Missing display key.");
            var quad = key.QuadAt(i == 0 ? -1 : positions[i - 1].Frame, end);
            if (i > 0 && Anchor == null && !positions[i - 1].Quad.CanInterpolateTo(quad))
                throw new InvalidDataException("A display must stay convex between keys.");
            positions[i] = (key.Frame, quad, key.Opacity);
        }
        var local = new FilmFormat(Width, Height, format.FrameRate, duration, format.TickRate);
        var labels = Array.ConvertAll(Labels, layer => prepare(layer, local));
        FilmDraw? clear = Diagram.Sky == null ? (target, _) => target.Clear(default) : null;
        var draw = Diagram.Bind(scene, local, clear);
        var fill = FilmProject.Color(scene.Background);
        UiOffscreenSurface? surface = null;
        return (target, time) =>
        {
            if (background != null) background(target, time);
            else target.Clear(fill);
            int frame = time.Frame.Index - scene.Start;
            if (frame < positions[0].Frame || frame >= end) return;
            int lo = 0, hi = positions.Length;
            while (hi - lo > 1)
            {
                int j = (hi + lo) / 2;
                if (positions[j].Frame <= frame) lo = j;
                else hi = j;
            }
            var (first, quad, alpha) = positions[lo];
            // A missing Blender sample means the display was hidden. Never interpolate across cuts.
            if (Anchor != null && first != frame) return;
            if (hi < positions.Length && first != frame)
            {
                var next = positions[hi];
                float f = (float)(frame - first) / (next.Frame - first);
                quad = FilmQuad.Lerp(quad, next.Quad, f);
                alpha = float.Lerp(alpha, next.Alpha, f);
            }
            if (alpha <= 0) return;
            surface ??= new(Width, Height);
            draw(surface, time);
            foreach (var label in labels) label.Draw(surface, frame);
            quad.Draw(surface, target, alpha);
        };
    }
}
