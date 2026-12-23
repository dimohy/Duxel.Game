using System.Numerics;
using System.Runtime.CompilerServices;
using Duxel.Core;
using static System.MathF;

namespace Duxel.Game;

/// <summary>Continuous pigment motion, a fixed paper grain and a soft highlight roll-off.
/// Use Transition for a shot overlap and Finish as the film's final pass, before typography.</summary>
public sealed class FilmWatercolor
{
    private const int Period = 512;
    private static readonly float[] Noise = BuildNoise();
    private static readonly Vector2[] Halo = Enumerable.Range(0, 12).Select(i =>
        new Vector2(Cos(2.39996f * i), Sin(2.39996f * i)) * (3 + 2.5f * i)).ToArray();

    public float Pigment { get; }
    public float Wetness { get; }
    public float Exposure { get; }

    public FilmWatercolor(float pigment = 1, float wetness = 1, float exposure = 1)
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

    /// <summary>A moving feathered edge limits the time two silhouettes occupy the same pixels.</summary>
    public void Transition(UiSurfaceView previous, UiSurfaceView next, double seconds, float mix, int y,
        Span<UiColor> colors, Span<float> depth)
    {
        int offset = y * colors.Length;
        float t = (float)seconds * .115f, scale = 1080f / Math.Min(previous.Width, previous.Height);
        float v = (y + .5f) / previous.Height;
        for (int x = 0; x < colors.Length; ++x)
        {
            int i = offset + x;
            float u = (x + .5f) / colors.Length;
            var flow = Flow(new Vector2(x + .5f, y + .5f) * scale, t, out var eddy, out var dye, out var fiber, out _);
            float distance = Math.Clamp((previous.Depth[i] - next.Depth[i]) * 80, -1f, 1f);
            float front = eddy.X * .9f + flow.Y * .9f + dye.Y * .53f + fiber.Y * .15f + (.52f - v) * .43f;
            float sweep = mix + mix * (1 - mix) * (front * .72f + (u - .5f) * 1.68f +
                .22f * Sin(v * 6 + eddy.Y) + distance * .06f);
            float k = Smooth(Saturate((sweep - .36f) / .28f));
            depth[x] = float.Lerp(previous.Depth[i], next.Depth[i], k);
            if (k is 0 or 1) colors[x] = k == 0 ? previous.Colors[i] : next.Colors[i];
            else
            {
                var color = Vector4.Lerp(UiOffscreenSurface.Unpack(previous.Colors[i]), UiOffscreenSurface.Unpack(next.Colors[i]), k);
                var mist = Vector4.Lerp(new(.15f, .22f, .34f, 1), new(.95f, .74f, .52f, 1), Saturate(.22f + v * .57f + flow.X * .31f));
                colors[x] = UiOffscreenSurface.Pack(Vector4.Lerp(color, mist, Pigment * .42f * 4 * k * (1 - k)));
            }
        }
    }

    // UiSurfaceView.Colors rebuilds its span on every read, so callers read it once per row.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector3 Sample(ReadOnlySpan<UiColor> pixels, int w, int h, int x, int y)
    {
        var color = pixels[Math.Clamp(y, 0, h - 1) * w + Math.Clamp(x, 0, w - 1)].Rgba;
        return new Vector3(color & 255, color >> 8 & 255, color >> 16 & 255) * (1f / 255);
    }

    private static Vector3 Tap(ReadOnlySpan<UiColor> pixels, int w, int h, Vector2 p)
    {
        int x = (int)Floor(p.X), y = (int)Floor(p.Y);
        float u = p.X - x, v = p.Y - y;
        return Vector3.Lerp(Vector3.Lerp(Sample(pixels, w, h, x, y), Sample(pixels, w, h, x + 1, y), u),
            Vector3.Lerp(Sample(pixels, w, h, x, y + 1), Sample(pixels, w, h, x + 1, y + 1), u), v);
    }

    private static float Tone(float c) => c <= .84f ? c : 1 - .16f * Exp(-6.25f * (c - .84f));

    /// <summary>Filter the composed, opaque picture at the current time. Depth remains available to later passes.</summary>
    public void Finish(UiSurfaceView image, UiSurfaceView unused, double seconds, float mix, int y,
        Span<UiColor> colors, Span<float> depth)
    {
        int w = image.Width, h = image.Height;
        var pixels = image.Colors;
        image.Depth.Slice(y * w, w).CopyTo(depth);
        float scale = Math.Min(w, h) / 1080f, t = (float)seconds * .115f;
        float v = (y + .5f) / h;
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
            var color = Tap(pixels, w, h, q);
            var fine = (Tap(pixels, w, h, q + along * 1.3f) + Tap(pixels, w, h, q - along * 1.3f) +
                Tap(pixels, w, h, q + side * .87f) + Tap(pixels, w, h, q - side * .87f)) * .25f;
            var coarse = (Tap(pixels, w, h, q + along * 3.6f) + Tap(pixels, w, h, q - along * 3.6f) +
                Tap(pixels, w, h, q + side * 2.3f) + Tap(pixels, w, h, q - side * 2.3f)) * .25f;
            float contour = Abs(Vector3.Dot(coarse - color, luma));
            color = color * .54f + fine * .36f + coarse * .1f;
            var haze = Vector3.Zero;
            var (sin, cos) = SinCos(flow.Y);
            foreach (var delta in Halo)
            {
                var pos = q + new Vector2(delta.X * cos - delta.Y * sin, delta.Y * cos + delta.X * sin) * scale;
                var s = Sample(pixels, w, h, (int)pos.X, (int)pos.Y);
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
