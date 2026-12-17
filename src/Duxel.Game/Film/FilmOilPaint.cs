using System.Numerics;
using Duxel.Core;
using static System.MathF;

namespace Duxel.Game;

/// <summary>A dry oil finish for illustrated scenes. Sample along local contours, keep both sides of
/// a silhouette distinct, and add a fixed canvas tooth before captions. Radius is in pixels at a
/// short side of 1080. The pass preserves depth and opacity.</summary>
public sealed class FilmOilPaint
{
    public float Radius { get; }
    public float Strength { get; }
    public float Grain { get; }

    public FilmOilPaint(float radius = 3.6f, float strength = .72f, float grain = .9f)
    {
        if (!(radius is >= 0 and <= 24)) throw new ArgumentOutOfRangeException(nameof(radius));
        if (!(strength is >= 0 and <= 1)) throw new ArgumentOutOfRangeException(nameof(strength));
        if (!(grain is >= 0 and <= 3)) throw new ArgumentOutOfRangeException(nameof(grain));
        (Radius, Strength, Grain) = (radius, strength, grain);
    }

    private static readonly float[] Tooth = MakeGrain();
    private static float[] MakeGrain()
    {
        var data = new float[512 * 512];
        uint state = 47;
        for (int i = 0; i < data.Length; i++)
        {
            state ^= state << 13;
            state ^= state >> 17;
            state ^= state << 5;
            data[i] = (state >> 9) * (1f / 4194304) - 1;
        }
        return data;
    }

    private static float Noise(int x, int y) => Tooth[((y & 511) << 9) | (x & 511)];
    private static float Luma(Vector3 c) => Vector3.Dot(c, new(.263f, .655f, .082f));
    private static Vector3 Pixel(UiSurfaceView input, int x, int y)
    {
        int i = Math.Clamp(y, 0, input.Height - 1) * input.Width + Math.Clamp(x, 0, input.Width - 1);
        var c = input.Colors[i].Rgba;
        return new(c & 255, (c >> 8) & 255, (c >> 16) & 255);
    }

    public void Finish(UiSurfaceView image, UiSurfaceView unused, double seconds, float mix, int y,
        Span<UiColor> colors, Span<float> depth)
    {
        int w = image.Width;
        image.Depth.Slice(y * w, w).CopyTo(depth);
        if (Strength == 0)
        {
            image.Colors.Slice(y * w, w).CopyTo(colors);
            return;
        }
        float radius = Radius * Min(image.Width, image.Height) / 1080f;
        int step = Math.Max(1, (int)(radius * .6f));
        for (int x = 0; x < w; x++)
        {
            var color = Pixel(image, x, y);
            var across = Pixel(image, x + step, y) - Pixel(image, x - step, y);
            var down = Pixel(image, x, y + step) - Pixel(image, x, y - step);
            float seed = Noise(x, y);
            var tangent = new Vector2(-Luma(down), Luma(across));
            float edge = tangent.Length();
            // Quiet regions use a slowly varying direction. The same canvas is reused for every instant.
            float tilt = Noise(x >> 4, y >> 4) * .51f;
            var axis = new Vector2(tilt - .46f, 1);
            if (tangent.Y < 0) tangent = -tangent;
            tangent = Vector2.Normalize(tangent + axis * 4);
            var normal = new Vector2(-tangent.Y, tangent.X);
            float pull = radius * (.84f + .21f * Noise(x >> 2, y >> 2));
            float chalk = seed * .42f;
            float mass = 1.8f;
            var sum = color * mass;
            for (int i = -3; i <= 3; ++i)
            {
                if (i == 0) continue;
                int dx = (int)Round(tangent.X * pull * i / 2);
                int dy = (int)Round(tangent.Y * pull * i / 2);
                var pigment = Pixel(image, x + dx, y + dy);
                // An edge-aware weight keeps tiny points of light and fine details intact.
                float contrast = Vector3.DistanceSquared(pigment, color);
                float weight = (1.1f - .154f * Abs(i)) / (1 + contrast * .00045f);
                sum += pigment * weight;
                mass += weight;
                chalk += .296f * Noise(x + dx, y + dy);
            }
            var bristles = normal * ((.41f + .34f * Noise(x >> 1, y >> 1)) * radius);
            var offset = Pixel(image, x + (int)Round(bristles.X), y + (int)Round(bristles.Y));
            float narrow = Math.Clamp(edge * .021f, 0, 1);
            var result = Vector3.Lerp(sum / mass, offset, .076f * (1 - .55f * narrow));
            float ridge = Noise(x + (int)Round(tangent.X), y + (int)Round(tangent.Y));
            float tooth = Grain * (chalk * 6.2f + 2.4f * ridge + .74f * Noise(x >> 1, y >> 1));
            result += new Vector3(tooth * (.38f + .004f * Luma(result)));
            result = Vector3.Lerp(color, result, Strength);
            byte alpha = (byte)(image.Colors[y * w + x].Rgba >> 24);
            colors[x] = new(Byte(result.X), Byte(result.Y), Byte(result.Z), alpha);
        }
        static byte Byte(float a) => (byte)Math.Clamp(a + .5f, 0, 255);
    }
}
