using System.Numerics;
using System.Text.Json.Serialization;
using Duxel.Core;

namespace Duxel.Game.Content;

/// <summary>Times in a diagram are relative to the shot, positions in pixels, angles in clockwise degrees.</summary>
public enum FilmFigureKind { Line, Arrow, Ellipse, Arc, Glow, Bar, Cloud, Globe }
public enum FilmEasing { Smooth, Linear, Hold }

public sealed record FilmKey(int Frame)
{
    public float? X { get; init; }
    public float? Y { get; init; }
    public float? Rotation { get; init; }
    public float? Scale { get; init; }
    public float? Opacity { get; init; }
    public float? Reveal { get; init; }
    public FilmEasing Ease { get; init; }
}

/// <summary>One column per animated property after the initial pose. Omit Frames for one row per frame.</summary>
public sealed record FilmSamples
{
    public int[]? Frames { get; init; }
    public float[]? X { get; init; }
    public float[]? Y { get; init; }
    public float[]? Rotation { get; init; }
    public float[]? Scale { get; init; }
    public float[]? Opacity { get; init; }
    public float[]? Reveal { get; init; }
    public FilmEasing Ease { get; init; }

    internal int Count()
    {
        int count = (X ?? Y ?? Rotation ?? Scale ?? Opacity ?? Reveal)?.Length ?? 0;
        bool Fits(Array? a) => a == null || a.Length == count;
        if (count is < 1 or > 8192 || !Fits(Frames) || !Fits(X) || !Fits(Y) || !Fits(Rotation) ||
            !Fits(Scale) || !Fits(Opacity) || !Fits(Reveal) || !Enum.IsDefined(Ease))
            throw new InvalidDataException("Use one to 8192 samples and the same length for each supplied column.");
        return count;
    }
}

public sealed record FilmFigure(FilmFigureKind Kind, float X, float Y, string Color)
{
    public int Start { get; init; }
    public int? End { get; init; }
    public string? Tint { get; init; }
    public float Width { get; init; }
    public float Height { get; init; }
    public float Stroke { get; init; }
    public float Head { get; init; }
    public bool OpenHead { get; init; }
    public float Radius { get; init; }
    public float Rotation { get; init; }
    public float Scale { get; init; } = 1;
    public float Sweep { get; init; } = 360;
    public float Opacity { get; init; } = 1;
    public float Reveal { get; init; } = 1;
    public int Count { get; init; }
    public int Seed { get; init; }
    public FilmKey[] Keys { get; init; } = [];
    public FilmSamples? Samples { get; init; }
    public FilmGlobeStyle? Surface { get; init; }
    /// <summary>Degrees per second around a globe's own axis. Rotation tilts that axis on screen.</summary>
    public float Spin { get; init; }
}

public sealed record FilmSky(string Color, string Tint, int Seed = 7, int Stars = 630);
public sealed record FilmShading(string Color, FilmShadeStop[] Stops)
{
    public FilmShadeWindow? Window { get; init; }
    internal FilmShade Create(FilmFormat format) => new(format, FilmProject.Color(Color), Stops, Window);
}

/// <summary>Draw over a baked or model scene, or bind a stand-alone diagram in a project without a script.</summary>
public sealed record FilmDiagram(FilmFigure[] Figures)
{
    public FilmSky? Sky { get; init; }

    internal FilmDraw Bind(FilmScene scene, FilmFormat format, FilmDraw? source)
    {
        if (Figures is not { Length: <= 4096 } || Figures.Any(item => item == null))
            throw new InvalidDataException("A diagram needs a list of at most 4096 figures.");
        if (Sky != null && source != null)
            throw new InvalidDataException("Use an opaque sky only on a stand-alone diagram.");
        int frames = scene.End - scene.Start;
        UiColor background = FilmProject.Color(scene.Background);
        if (Figures.Any(item => item.Count < 0) || Figures.Sum(item => (long)item.Count) > 100_000)
            throw new InvalidDataException("Invalid particle count or too many particles in one diagram.");
        var tracks = Array.ConvertAll(Figures, item => new Track(item, frames));
        var sky = Sky == null ? null : new FilmStarfield(FilmProject.Color(Sky.Color),
            FilmProject.Color(Sky.Tint), Sky.Seed, Sky.Stars);
        FilmCanvas? canvas = null;
        return (target, time) =>
        {
            canvas ??= new(target);
            canvas.Reset(target);
            if (source != null) source(target, time);
            else if (sky != null) sky.Draw(canvas, time.Frame.Seconds);
            else target.Clear(background);
            int frame = Math.Clamp(time.Frame.Index - scene.Start, 0, frames - 1);
            foreach (var track in tracks) track.Draw(canvas, frame, frame / (double)format.FrameRate);
        };
    }

    private readonly record struct Pose(int Frame, Vector2 Position, float Rotation, float Scale,
        float Opacity, float Reveal, FilmEasing Ease)
    {
        internal Pose At(int frame, Pose to)
        {
            float u = (float)(frame - Frame) / (to.Frame - Frame);
            u = to.Ease switch
            {
                FilmEasing.Hold => 0,
                FilmEasing.Smooth => u * u * (3 - 2 * u),
                _ => u
            };
            return new(frame, Vector2.Lerp(Position, to.Position, u), float.Lerp(Rotation, to.Rotation, u),
                float.Lerp(Scale, to.Scale, u), float.Lerp(Opacity, to.Opacity, u), float.Lerp(Reveal, to.Reveal, u), to.Ease);
        }
    }

    private sealed class Track
    {
        private readonly FilmFigure _figure;
        private readonly UiColor _color, _tint;
        private readonly Pose[] _poses;
        private readonly int _end;
        private readonly FilmParticleCloud? _cloud;
        private readonly FilmGlobe? _globe;

        internal Track(FilmFigure figure, int duration)
        {
            _figure = figure;
            _end = figure.End ?? duration;
            _color = FilmProject.Color(figure.Color);
            _tint = figure.Tint == null ? _color : FilmProject.Color(figure.Tint);
            static bool Size(float value) => value is >= 0 and <= 100_000;
            static bool Distance(float value) => Math.Abs(value) <= 100_000;
            if (figure.Start < 0 || _end > duration || _end <= figure.Start ||
                !Distance(figure.Width) || !Distance(figure.Height) ||
                !Size(figure.Stroke) || !Size(figure.Head) || !Size(figure.Radius) ||
                !(Math.Abs(figure.Sweep) <= 360) || figure.Keys is not { Length: <= 8192 } ||
                (figure.OpenHead && figure.Kind != FilmFigureKind.Arrow) || !Distance(figure.Spin) ||
                (figure.Kind != FilmFigureKind.Globe && (figure.Surface != null || figure.Spin != 0)) ||
                (figure.Kind != FilmFigureKind.Cloud && figure.Count != 0))
                throw new InvalidDataException("Invalid diagram time, dimension or key count.");
            bool line = (figure.Width != 0 || figure.Height != 0) && figure.Stroke > 0;
            bool box = figure.Width > 0 && figure.Height > 0;
            bool valid = figure.Kind switch
            {
                FilmFigureKind.Line => line,
                FilmFigureKind.Arrow => line && figure.Head > 0,
                FilmFigureKind.Globe => figure.Radius > 0 && figure.Surface is { } style && Enum.IsDefined(style),
                FilmFigureKind.Arc => figure.Radius > 0 && figure.Sweep != 0 && figure.Stroke > 0,
                FilmFigureKind.Bar => box && figure.Radius <= .5f * Math.Min(figure.Width, figure.Height),
                FilmFigureKind.Ellipse or FilmFigureKind.Glow => box,
                FilmFigureKind.Cloud => figure.Count is > 0 and <= 30_000 && figure.Radius > 0,
                _ => false
            };
            if (!valid) throw new InvalidDataException($"Invalid dimensions for {figure.Kind}.");
            if (figure.Kind == FilmFigureKind.Cloud) _cloud = new(figure.Count, figure.Seed);
            if (figure.Surface is { } surface) _globe = new(surface, figure.Seed);
            var columns = figure.Samples;
            if (columns != null && figure.Keys.Length > 0)
                throw new InvalidDataException("Provide either diagram keys or sampled columns.");
            int rows = columns?.Count() ?? figure.Keys.Length;
            _poses = new Pose[1 + rows];
            _poses[0] = new(figure.Start, new(figure.X, figure.Y), figure.Rotation, figure.Scale, figure.Opacity,
                figure.Reveal, FilmEasing.Linear);
            for (int i = 0; i < rows; ++i)
            {
                var p = _poses[i];
                Pose next;
                if (columns is { } c)
                    next = new(c.Frames?[i] ?? p.Frame + 1, new(c.X?[i] ?? p.Position.X, c.Y?[i] ?? p.Position.Y),
                        c.Rotation?[i] ?? p.Rotation, c.Scale?[i] ?? p.Scale, c.Opacity?[i] ?? p.Opacity,
                        c.Reveal?[i] ?? p.Reveal, c.Ease);
                else
                {
                    var k = figure.Keys[i] ?? throw new InvalidDataException("Empty diagram key.");
                    next = new(k.Frame, new(k.X ?? p.Position.X, k.Y ?? p.Position.Y),
                        k.Rotation ?? p.Rotation, k.Scale ?? p.Scale, k.Opacity ?? p.Opacity, k.Reveal ?? p.Reveal, k.Ease);
                }
                if (next.Frame <= p.Frame || next.Frame >= _end || !Enum.IsDefined(next.Ease))
                    throw new InvalidDataException("Diagram keys must follow the initial pose in strictly increasing order.");
                _poses[i + 1] = next;
            }
            foreach (var p in _poses)
                if (!Distance(p.Position.X) || !Distance(p.Position.Y) || !Distance(p.Rotation) ||
                    !(p.Scale is >= 0 and <= 64 && p.Opacity is >= 0 and <= 1 && p.Reveal is >= 0 and <= 1))
                    throw new InvalidDataException("Invalid diagram pose. Use finite values and unit opacity and reveal.");
        }

        private Pose Sample(int frame)
        {
            int lo = 0, hi = _poses.Length;
            while (hi - lo > 1)
            {
                int mid = (lo + hi) / 2;
                if (_poses[mid].Frame <= frame) lo = mid;
                else hi = mid;
            }
            return hi < _poses.Length ? _poses[lo].At(frame, _poses[hi]) : _poses[lo];
        }

        internal void Draw(FilmCanvas canvas, int frame, double seconds)
        {
            var f = _figure;
            if (frame < f.Start || frame >= _end) return;
            var p = Sample(frame);
            if (p.Opacity <= 0 || p.Scale <= 0) return;
            UiColor Alpha(UiColor c) => new((c.Rgba & 0xffffff) | (uint)MathF.Round(p.Opacity * 255) << 24);
            canvas.Transform = Matrix3x2.CreateScale(p.Scale) * Matrix3x2.CreateRotation(p.Rotation * (MathF.PI / 180))
                * Matrix3x2.CreateTranslation(p.Position);
            var size = new Vector2(f.Width, f.Height);
            UiColor color = Alpha(_color);
            switch (f.Kind)
            {
                case FilmFigureKind.Arrow:
                    canvas.Arrow(Vector2.Zero, size * p.Reveal, f.Stroke, f.Head, color, f.OpenHead);
                    break;
                case FilmFigureKind.Line:
                    if (p.Reveal > 0) canvas.Line(Vector2.Zero, size * p.Reveal, f.Stroke, color);
                    break;
                case FilmFigureKind.Ellipse:
                    canvas.GradientEllipse(Vector2.Zero, size * (.5f * p.Reveal), color, Alpha(_tint), f.Stroke);
                    break;
                case FilmFigureKind.Glow:
                    canvas.Glow(Vector2.Zero, size * (.5f * p.Reveal), color);
                    break;
                case FilmFigureKind.Arc:
                    canvas.Arc(Vector2.Zero, f.Radius, 0, f.Sweep / 360 * MathF.Tau * p.Reveal, f.Stroke, color);
                    break;
                case FilmFigureKind.Bar:
                    canvas.Bar(size, f.Radius, color, Alpha(_tint), p.Reveal);
                    break;
                case FilmFigureKind.Globe:
                    _globe!.Draw(canvas, p.Position, f.Radius * p.Scale * p.Reveal,
                        (float)(f.Spin * seconds % 360) * (MathF.PI / 180), p.Rotation * (MathF.PI / 180), color, _tint);
                    break;
                case FilmFigureKind.Cloud:
                    _cloud!.Draw(canvas, seconds, f.Radius, p.Reveal, color, Alpha(_tint));
                    break;
            }
        }
    }
}
