using System.Numerics;
using Duxel.Core;
using Duxel.Game;
using Duxel.Game.Content;
using static System.MathF;

internal sealed class Production : IFilmScript
{
    public Film Create(FilmProject project)
    {
        var story = project.Read();
        var effects = new List<FilmRegion>();
        return project.Create(story, (scene, format) =>
        {
            var pass = new Pass(project, scene, format);
            pass.AddSounds(effects, scene, format);
            return pass.Draw;
        }, arrange: source => effects.Count == 0 ? source : new FilmAudio([.. source.Regions, .. effects]));
    }
}

internal sealed record Weather(string Actor, float Lantern, float Wind, float Walk, bool Fox,
    string Scarf, string Coat, int Seed, float Foley = 0, bool ShowSkeleton = false,
    float? StudyAngle = null, float? CompareAngle = null);

/// <summary>The distant landscape is painted once. Only the moving layers are evaluated for every frame.
/// The canvas, character and shadow projections all use a 1080 by 1920 design grid.</summary>
internal sealed partial class Pass
{
    private const int W = 1080, H = 1920;
    private readonly Weather _weather;
    private readonly uint _scarf, _coat;
    private readonly float _scale;
    private readonly UiOffscreenSurface _ground;
    private readonly FilmCanvas _g;
    private readonly float[] _noise = new float[512 * 512];

    partial void Valley(Random random);
    partial void Meadow(Random random);
    partial void Journey(float seconds);
    partial void Fox(float seconds, float travel);

    public Pass(FilmProject project, FilmScene scene, FilmFormat format)
    {
        var weather = scene.Settings<Weather>();
        if (weather.StudyAngle is null && format.Width * 16L != format.Height * 9L)
            throw new ArgumentException("Use a 9:16 canvas for the mountain pass.");
        if (weather.StudyAngle is < -180 or > 180 || weather.CompareAngle is < -180 or > 180)
            throw new ArgumentException("Use angles between -180 and 180 degrees.");
        if (weather.CompareAngle.HasValue && (!weather.StudyAngle.HasValue || format.Width % 2 != 0))
            throw new ArgumentException("For compareAngle, specify studyAngle and an even canvas width.");
        if (!(weather.Lantern is >= 0 and <= 3 && weather.Wind is >= -1.5f and <= 1.5f &&
            weather.Walk is >= 0 and <= 1.6f))
            throw new ArgumentException("Use a lantern from 0 to 3, wind from -1.5 to 1.5 and walk from 0 to 1.6.");
        if (weather.Foley is not (>= 0 and <= 1)) throw new ArgumentException("Foley must be between 0 and 1.");
        _weather = weather;
        _scarf = Rgb(FilmProject.Color(weather.Scarf));
        _coat = Rgb(FilmProject.Color(weather.Coat));
        _walker = new(project.ReadModel(weather.Actor), _coat, weather.Walk, weather.Wind,
            format.SecondsAt(scene.End) - format.SecondsAt(scene.Start));
        _scale = format.Width / (float)W;
        // A two-camera study reuses the landscape buffer for each half of the frame.
        _ground = weather.CompareAngle.HasValue ? new(format.Width / 2, format.Height) : new(W, H);
        _g = new(_ground);
        if (weather.StudyAngle.HasValue) return;
        var random = new Random(weather.Seed);
        for (int i = 0; i < _noise.Length; i++) _noise[i] = random.NextSingle() * 2 - 1;
        Sky(random);
        Mountains(random);
        Valley(random);
        Meadow(random);
    }

    public void Draw(UiOffscreenSurface target, FilmSceneTime time)
    {
        _g.Reset(target);
        float t = (float)time.LocalSeconds;
        if (_weather.StudyAngle.HasValue)
        {
            Journey(t);
            return;
        }
        _g.Transform = Matrix3x2.CreateScale(_scale);
        if (target.Width == W) _ground.RgbaPixels.CopyTo(target.RgbaPixels);
        else Parallel.For(0, target.Height, y =>
        {
            var dst = target.Colors.Slice(y * target.Width, target.Width);
            var src = _ground.Colors.Slice((int)((y + .5f) / _scale) * W, W);
            for (int i = 0; i < dst.Length; i++) dst[i] = src[(int)((i + .5f) / _scale)];
        });
        Night(t);
        Reflections(t);
        Breeze(t);
        Journey(t);
    }

    private static uint Rgb(UiColor c) => (c.Rgba & 255) << 16 | (c.Rgba & 0xff00) | (c.Rgba >> 16 & 255);
    private static float Sat(float t) => Math.Clamp(t, 0, 1);
    private static float Smooth(float a, float b, float t)
    {
        float v = Sat((t - a) / (b - a));
        return v * v * (3 - 2 * v);
    }
    private static float Sq(float v) => v * v;
    private static float R(Random random, float a = 0, float b = 1) => float.Lerp(a, b, random.NextSingle());
    private static Vector3 V(uint rgb) => new(rgb >> 16, rgb >> 8 & 255, rgb & 255);
    private static UiColor Ink(Vector3 v, float opacity = 1) => new(
        (byte)Math.Clamp(v.X + .5f, 0, 255), (byte)Math.Clamp(v.Y + .5f, 0, 255),
        (byte)Math.Clamp(v.Z + .5f, 0, 255), (byte)(Sat(opacity) * 255 + .5f));
    private static UiColor C(uint rgb, float opacity = 1) =>
        new((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb, (byte)(Sat(opacity) * 255 + .5f));
    private static Vector3 Mix(uint a, uint b, float t) => Vector3.Lerp(V(a), V(b), Sat(t));
    private static Vector3 Pixel(UiColor color) => V(Rgb(color));
    private float D(int x, int y) => _noise[(x & 511) + ((y & 511) << 9)];
    private float Noise(float x, float y)
    {
        int i = (int)Floor(x), j = (int)Floor(y);
        float u = x - i, v = y - j;
        u = u * u * (3 - 2 * u);
        v = v * v * (3 - 2 * v);
        return float.Lerp(float.Lerp(D(i, j), D(i + 1, j), u), float.Lerp(D(i, j + 1), D(i + 1, j + 1), u), v);
    }
    private float Fbm(float x, float y) => Noise(x, y) +
        .5f * Noise(2.1f * x + 11, 2.03f * y) + .25f * Noise(4.51f * x, 4.37f * y + 47) +
        .125f * Noise(9.38f * x + 21, 9.21f * y);

    private void Mark(Vector2 a, Vector2 b, Vector2 c, float width, UiColor root, UiColor tip,
        float taper = .91f, float dry = 0) => _g.Brush(a, b, c, new(root, tip, width, taper, dry));
}
