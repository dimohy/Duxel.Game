using System.Numerics;
using Duxel.Core;

namespace Duxel.Game;

/// <summary>Deterministic star field with a cached nebula. Time is absolute so a scrub is independent of playback history.</summary>
public sealed class FilmStarfield
{
    private readonly record struct Star(float X, float Y, float Size, float Phase);
    private readonly UiColor _black, _blue;
    private readonly int _seed;
    private readonly Star[] _stars;
    private int _width;
    private UiColor[] _plane = [];

    public FilmStarfield(UiColor ground, UiColor mist, int seed = 7, int stars = 630)
    {
        if (stars is < 0 or > 20_000) throw new ArgumentOutOfRangeException(nameof(stars));
        _black = ground;
        _blue = mist;
        _seed = seed;
        var rng = new Random(seed);
        _stars = new Star[stars];
        for (int j = 0; j < stars; ++j)
            _stars[j] = new(rng.NextSingle(), rng.NextSingle(), rng.NextSingle(), rng.NextSingle() * MathF.Tau);
    }

    private static float Sample(int x, int y, int seed)
    {
        uint n = unchecked((uint)x * 0x9e3779b9 + (uint)y * 0x84222325 + (uint)seed * 0xb5297a4d);
        n ^= n >> 16;
        n = unchecked(n * 0x7feb352d);
        n ^= n >> 15;
        n = unchecked(n * 0x846ca68b);
        return (n ^ (n >> 16)) * (1f / uint.MaxValue);
    }

    private float Noise(float x, float y)
    {
        int ix = (int)MathF.Floor(x), iy = (int)MathF.Floor(y);
        float u = x - ix, v = y - iy;
        u *= u * (3 - 2 * u);
        v *= v * (3 - 2 * v);
        return float.Lerp(float.Lerp(Sample(ix, iy, _seed), Sample(ix + 1, iy, _seed), u),
            float.Lerp(Sample(ix, iy + 1, _seed), Sample(ix + 1, iy + 1, _seed), u), v);
    }

    private UiColor[] Clouds(int width, int height)
    {
        var pixels = new UiColor[checked(width * height)];
        Vector4 ground = UiOffscreenSurface.Unpack(_black), tint = UiOffscreenSurface.Unpack(_blue);
        Parallel.For(0, height, y =>
        {
            for (int x = 0; x < width; ++x)
            {
                float a = (x - .5f * width) / width, b = (y - .46f * height) / width;
                float i = 2.6f * a, j = 3.7f * b + .7f * a;
                float warp = Noise(i - 6, j + 29) - .5f;
                float u = i + warp, v = j + warp;
                float sum = 0, weight = .47f;
                for (int k = 0; k < 7; ++k)
                {
                    sum += weight * Noise(u, v);
                    weight *= .57f;
                    (u, v) = (1.72f * u - 1.18f * v + 7, 1.18f * u + 1.72f * v + 31);
                }
                float d = b + .31f * a + .35f * warp;
                float falloff = MathF.Exp(-3.1f * d * d - 1.7f * b * b - .61f * a * a);
                float haze = MathF.Pow(Math.Clamp(1.57f * sum - .369f, 0, 1), 2.47f) * falloff;
                float grain = (Sample(x, y, _seed) - .5f) * (.0043f + haze * .024f);
                var rgb = Vector4.Lerp(ground, tint, haze) + new Vector4(grain);
                rgb.W = 1;
                pixels[y * width + x] = UiOffscreenSurface.Pack(rgb);
            }
        });
        return pixels;
    }

    public void Draw(FilmCanvas canvas, double seconds)
    {
        if (!double.IsFinite(seconds)) throw new ArgumentOutOfRangeException(nameof(seconds));
        int w = canvas.Target.Width, h = canvas.Target.Height;
        if (_width != w || _plane.Length != w * h)
        {
            _plane = Clouds(w, h);
            _width = w;
        }
        _plane.AsSpan().CopyTo(canvas.Target.Colors);
        float t = (float)seconds, unit = w / 1080f;
        foreach (var star in _stars)
        {
            float depth = star.Size * star.Size * star.Size;
            float v = star.Y + .005f * MathF.Sin(t * .14f + star.Phase);
            float u = star.X + t * (.00044f + depth * .0023f);
            Vector2 p = new((u - MathF.Floor(u)) * w, v * h);
            float r = (.43f + 1.57f * depth) * unit;
            float lift = .71f + .29f * MathF.Sin(.87f * t + star.Phase);
            var light = new UiColor(207, 227, 255, (byte)((56 + depth * 184) * lift));
            if (star.Size > .932f) canvas.Glow(p, new(6 * r), new(102, 167, 255, (byte)(51 * lift)));
            canvas.Ellipse(p, new(r), light);
            if (star.Size > .991f)
            {
                canvas.Glow(p, new(r * 6, r * .53f), light);
                canvas.Glow(p, new(r * .53f, r * 7), light);
            }
        }
    }
}
