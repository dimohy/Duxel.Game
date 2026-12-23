using System.Numerics;
using Duxel.Core;
using static System.MathF;

// The original per-sample implementation of FilmWatercolor.Finish. FilmFinishTests compares the
// shipped pass with it bit for bit, so an intentional change of the look must update both.

internal sealed class WatercolorReference
{
    private const int Period = 512;
    private static readonly float[] Noise = BuildNoise();
    private static readonly Vector2[] Halo = Enumerable.Range(0, 12).Select(i =>
        new Vector2(Cos(2.39996f * i), Sin(2.39996f * i)) * (3 + 2.5f * i)).ToArray();

    public float Pigment { get; }
    public float Wetness { get; }
    public float Exposure { get; }

    public WatercolorReference(float pigment = 1, float wetness = 1, float exposure = 1)
    {
        if (!(pigment is >= 0 and <= 2)) throw new ArgumentOutOfRangeException(nameof(pigment));
        if (!(wetness is >= 0 and <= 2)) throw new ArgumentOutOfRangeException(nameof(wetness));
        if (!(exposure is > 0 and <= 4)) throw new ArgumentOutOfRangeException(nameof(exposure));
        (Pigment, Wetness, Exposure) = (pigment, wetness, exposure);
    }

    private static float Fraction(float v) => v - Floor(v);
    private static float Smooth(float u) => u * u * (3 - 2 * u);
    private static float Saturate(float u) => Math.Clamp(u, 0, 1);

    // Cache lattice values, not animation frames. The same frame can be revisited in any order.
    private static float[] BuildNoise()
    {
        var table = new float[Period * Period];
        for (int y = 0; y < Period; y++)
        for (int x = 0; x < Period; x++)
        {
            float a = Fraction(x * .1031f), b = Fraction(y * .103f), c = Fraction(x * .0973f);
            float d = a * (b + 33.33f) + b * (c + 33.33f) + c * (a + 33.33f);
            table[y * Period + x] = Fraction((a + d + b + d) * (c + d)) - .5f;
        }
        return table;
    }

    private static float Grain(int x, int y) => Noise[(y & (Period - 1)) * Period + (x & (Period - 1))];

    private static float Field(Vector2 p)
    {
        int x = (int)Floor(p.X), y = (int)Floor(p.Y);
        float u = Smooth(p.X - x), v = Smooth(p.Y - y);
        return float.Lerp(float.Lerp(Grain(x, y), Grain(x + 1, y), u),
            float.Lerp(Grain(x, y + 1), Grain(x + 1, y + 1), u), v);
    }

    private static Vector2 Weave(Vector2 p) => new(Field(p), Field(p + new Vector2(47.37f)));

    private static Vector2 Flow(Vector2 p, float t, out Vector2 eddy, out Vector2 dye, out Vector2 fiber, out Vector2 fringe)
    {
        var flow = Weave(p * .0021f + new Vector2(.43f, -.35f) * t);
        var v = p + 152 * flow;
        eddy = Weave(v * .0049f + new Vector2(-.37f, .47f) * t);
        v += 56 * eddy;
        dye = Weave(v * .013f + new Vector2(-.52f, .33f) * t);
        var strand = new Vector2(.012f * v.X + .003f * v.Y, .051f * v.Y + .013f * v.X);
        fiber = Weave(strand + 3.4f * dye + .68f * eddy + new Vector2(.36f, .02f) * t);
        fringe = Weave(v * .14f + fiber * .85f - new Vector2(.17f * t));
        return flow;
    }

    private static Vector3 Sample(UiSurfaceView image, int x, int y)
    {
        var color = image.Colors[Math.Clamp(y, 0, image.Height - 1) * image.Width + Math.Clamp(x, 0, image.Width - 1)].Rgba;
        return new Vector3(color & 255, color >> 8 & 255, color >> 16 & 255) * (1f / 255);
    }

    private static Vector3 Tap(UiSurfaceView image, Vector2 p)
    {
        int x = (int)Floor(p.X), y = (int)Floor(p.Y);
        float u = p.X - x, v = p.Y - y;
        return Vector3.Lerp(Vector3.Lerp(Sample(image, x, y), Sample(image, x + 1, y), u),
            Vector3.Lerp(Sample(image, x, y + 1), Sample(image, x + 1, y + 1), u), v);
    }

    private static float Tone(float c) => c <= .84f ? c : 1 - .16f * Exp(-6.25f * (c - .84f));

    public void Finish(UiSurfaceView image, UiSurfaceView unused, double seconds, float mix, int y,
        Span<UiColor> colors, Span<float> depth)
    {
        image.Depth.Slice(y * image.Width, image.Width).CopyTo(depth);
        float scale = Math.Min(image.Width, image.Height) / 1080f, t = (float)seconds * .115f;
        float v = (y + .5f) / image.Height;
        Vector3 luma = new(.254f, .666f, .08f);
        for (int x = 0; x < colors.Length; ++x)
        {
            var p = new Vector2(x + .5f, y + .5f) / scale;
            var flow = Flow(p, t, out var eddy, out var dye, out var fiber, out var fringe);
            var granules = Weave(p * .51f);
            var spread = Wetness * (flow * 12 + eddy * 6 + dye * 4 + fiber * 2.5f) + fringe * 1.68f + granules * .94f;
            var q = new Vector2(x, y) + spread * (Pigment * scale);
            var along = Vector2.Normalize(new Vector2(1 + .87f * flow.X, 1.7f * (flow.Y + eddy.X) + .25f)) * scale;
            var side = new Vector2(along.Y, -along.X);
            var color = Tap(image, q);
            var fine = (Tap(image, q + along * 1.3f) + Tap(image, q - along * 1.3f) +
                Tap(image, q + side * .87f) + Tap(image, q - side * .87f)) * .25f;
            var coarse = (Tap(image, q + along * 3.6f) + Tap(image, q - along * 3.6f) +
                Tap(image, q + side * 2.3f) + Tap(image, q - side * 2.3f)) * .25f;
            float contour = Abs(Vector3.Dot(coarse - color, luma));
            color = color * .54f + fine * .36f + coarse * .1f;
            var haze = Vector3.Zero;
            var (sin, cos) = SinCos(flow.Y);
            foreach (var delta in Halo)
            {
                var pos = q + new Vector2(delta.X * cos - delta.Y * sin, delta.Y * cos + delta.X * sin) * scale;
                var s = Sample(image, (int)pos.X, (int)pos.Y);
                haze += s * s * s;
            }
            float tide = flow.Y * .096f + eddy.X * .06f + dye.X * .043f + fiber.Y * .041f + fringe.X * .028f;
            float ridge = Saturate(1 - Abs(fiber.Y - .16f) * 9);
            float chalk = granules.Y * .021f + Grain((int)p.X, (int)p.Y) * .036f + (ridge - .1f) * .021f;
            float pigment = .36f + .64f * Saturate(2 * Vector3.Dot(color, luma));
            color += new Vector3(pigment * (Pigment * (tide + chalk) - contour * .08f)) + haze * (.15f / Halo.Length);
            color += new Vector3(.042f, .016f, -.017f) * dye.Y + new Vector3(.014f, .021f, .041f) * eddy.Y;
            var radial = new Vector2(((x + .5f) / colors.Length - .5f) * .95f, (v - .5f) * 1.18f);
            color *= Exposure * (1 - .37f * radial.LengthSquared());
            colors[x] = UiOffscreenSurface.Pack(new(Tone(color.X), Tone(color.Y), Tone(color.Z), 1));
        }
    }
}
