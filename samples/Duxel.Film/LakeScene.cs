using System.Numerics;
using Duxel.Core;
using Duxel.Game;
using static System.MathF;

internal enum LakeLight { Moonlight, Daybreak, Morning }

/// <summary>One 20-second camera. Render the sky once per frame, then sample that same image in the water.</summary>
internal sealed partial class LakeScene
{
    public const int Width = 1920, Height = 1080, Frames = 480, Fps = 24;
    private const int Bank = 614;
    private const float Horizon = (float)Bank / Height;
    private const float Aspect = (float)Width / Height;
    private static readonly MotionTrack Orbit = new(MotionPlayback.Loop, 20_000, axis: Vector3.UnitZ, radians: Tau);
    private static readonly MotionState Origin = new(0);
    private readonly LakeLight _light;
    private readonly Vector2 _sun;
    private readonly UiOffscreenSurface _shore = new(Width, Bank);
    private readonly UiOffscreenSurface _picture = new(Width, Height);
    private readonly UiOffscreenSurface _focus = new(Width, Height);
    // The loops below read and write these on the graphics adapter.
    private readonly GpuArray<UiColor> _rocks, _pixels = new(Width * Height), _soft = new(Width * Height);
    private readonly GpuArray<Vector3> _sky = new(Width * Bank);
    private GpuArray<UiColor>? _small;
    private readonly FilmCanvas _canvas;
    private readonly Random _scatter;
    private readonly Vector3 _zenith, _blue, _haze, _key, _deep;
    private readonly float _radius;
    public UiSurfaceView Master => _picture.View;

    public LakeScene(LakeLight light)
    {
        _light = light;
        _scatter = new(5213 + (int)light);
        _canvas = new(_picture);
        (_sun, _radius, _zenith, _blue, _haze, _key, _deep) = light switch
        {
            LakeLight.Moonlight => (new Vector2(.718f, .302f), .049f, Rgb(0x070d26), Rgb(0x183b70), Rgb(0xfc8a62), Rgb(0xa4d8ff), Rgb(0x071a31)),
            LakeLight.Daybreak => (new Vector2(.61f, .396f), .058f, Rgb(0x1a2151), Rgb(0x895479), Rgb(0xffa762), Rgb(0xffb33e), Rgb(0x1c2342)),
            LakeLight.Morning => (new Vector2(.731f, .282f), .039f, Rgb(0x135a89), Rgb(0x7498ae), Rgb(0xffc37d), Rgb(0xffc965), Rgb(0x0f3b48)),
            _ => throw new ArgumentOutOfRangeException(nameof(light))
        };
        PaintShore();
        _rocks = new(_shore.Colors);
        PlantBank();
    }

    private static Vector3 Rgb(uint n) => new Vector3(n >> 16 & 255, n >> 8 & 255, n & 255) / 255;
    private static UiColor Color(uint rgb, float alpha = 1) =>
        new((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb, (byte)(Sat(alpha) * 255 + .5f));
    private static UiColor Color(Vector3 rgb) => UiOffscreenSurface.Pack(new(rgb, 1));
    private static float Sat(float x) => Math.Clamp(x, 0, 1);
    private static float Smooth(float lo, float hi, float x)
    {
        float a = Sat((x - lo) / (hi - lo));
        return a * a * (3 - 2 * a);
    }
    private float Next(float a, float b) => float.Lerp(a, b, _scatter.NextSingle());

    public void Draw(UiOffscreenSurface target, FilmSceneTime time)
    {
        var phase = (float)time.Frame.Phase(Frames);
        float t = DrawDistance(phase);
        DrawBank(t);
        DrawPlants(t);
        _focus.ApplyEffects(_picture, new(Exposure: 0, Saturation: 0, Vignette: 0, Glow: .027f));
        Finish();
        if (target.Width == Width && target.Height == Height) _picture.RgbaPixels.CopyTo(target.RgbaPixels);
        else if (target.Width == 1536 && target.Height == 864) Resize(target);
        else throw new ArgumentException("Select 1920 × 1080 or 1536 × 864.");
    }

    // A window onto the same water does not include the flowers at the camera's feet.
    public float DrawDistance(float phase)
    {
        var orbit = Orbit.Transform(Origin, (long)Round(phase * Orbit.DurationMilliseconds));
        var t = Tau * phase - (_light switch { LakeLight.Moonlight => .18f, LakeLight.Daybreak => .27f, _ => .38f }) * orbit.M12;
        var cycle = new Vector2(orbit.M11, orbit.M12);
        DrawSky(t, cycle);
        DrawLake(t);
        _pixels.CopyTo(_picture.Colors);
        return t;
    }

    // A 5:4 area filter. The two adjacent samples in each axis have exact integer weights.
    private void Resize(UiOffscreenSurface output)
    {
        int width = output.Width;
        var small = _small ??= new(width * output.Height);
        Gpu.For(width, output.Height, (x, y) =>
        {
            int i = y * 5 / 4 * Width + x * 5 / 4;
            float horizontal = ((x & 3) + 1) * .2f, vertical = ((y & 3) + 1) * .2f;
            var top = Vector4.Lerp(UiOffscreenSurface.Unpack(_pixels[i]), UiOffscreenSurface.Unpack(_pixels[i + 1]), horizontal);
            var bottom = Vector4.Lerp(UiOffscreenSurface.Unpack(_pixels[i + Width]), UiOffscreenSurface.Unpack(_pixels[i + Width + 1]), horizontal);
            small[y * width + x] = UiOffscreenSurface.Pack(Vector4.Lerp(top, bottom, vertical));
        });
        small.CopyTo(output.Colors);
    }

    private void Finish()
    {
        _soft.CopyFrom(_focus.Colors);
        Gpu.For(Width, Height, (x, y) =>
        {
            float u = (x + .5f) / Width - .5f, v = (y + .5f) / Height - .5f;
            float falloff = 1.035f - .47f * (u * u + v * v);
            int p = y * Width + x;
            var rgb = UiOffscreenSurface.Unpack(_soft[p]);
            if (x > 0 && y > 0 && x < Width - 1 && y < Height - 1)
            {
                var around = UiOffscreenSurface.Unpack(_soft[p - 1]) + UiOffscreenSurface.Unpack(_soft[p + 1]) +
                    UiOffscreenSurface.Unpack(_soft[p - Width]) + UiOffscreenSurface.Unpack(_soft[p + Width]);
                rgb = rgb * .62f + around * .095f;
            }
            float grain = (NoiseCell(x, y) - .5f) * .012f;
            _pixels[p] = UiOffscreenSurface.Pack(new(Highlight(rgb.X * falloff) + grain,
                Highlight(rgb.Y * falloff) + grain, Highlight(rgb.Z * falloff) + grain, 1));
        });
        _pixels.CopyTo(_picture.Colors);

        static float Highlight(float x) => x < .933f ? x : .933f + .062f * (1 - Exp(-16.1f * (x - .933f)));
    }
}
