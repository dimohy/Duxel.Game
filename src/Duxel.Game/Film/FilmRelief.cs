using System.Numerics;
using Duxel.Core;

namespace Duxel.Game;

/// <summary>The paper shadows of <see cref="UiRelief"/> on the graphics adapter, with the same pixels. Without an adapter the CPU
/// draws them. Use one instance per concurrent renderer to reuse its storage.</summary>
public sealed class FilmRelief
{
    private readonly UiRelief _cpu = new();
    private GpuArray<UiColor>? _colors;
    private GpuArray<float>? _depth, _map, _nearest;

    /// <param name="target">Opaque cutouts write depth. Transparent texels neither cast nor receive.</param>
    /// <param name="cast">Offset in pixels of a near-plane shadow on the far plane.</param>
    /// <param name="opacity">Maximum attenuation in display space. Alpha and depth are preserved.</param>
    /// <param name="radius">Radius of the percentage-closer filter in shadow texels.</param>
    /// <param name="bias">Suppress shadows between near-coplanar layers in normalized depth.</param>
    public void Shade(UiOffscreenSurface target, Vector2 cast, float opacity = .35f, int radius = 2, float bias = 0)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (!Gpu.IsAvailable)
        {
            _cpu.Shade(target, cast, opacity, radius, bias: bias);
            return;
        }
        Check(target.Width, target.Height, cast, opacity, radius, bias);
        if (cast == Vector2.Zero || opacity == 0) return;
        if (!IsNormalized(target.Depth)) throw new ArgumentException("Depth must be finite and normalized.", nameof(target));
        int count = target.Width * target.Height;
        Fit(ref _colors, count).CopyFrom(target.Colors);
        Fit(ref _depth, count).CopyFrom(target.Depth);
        Shade(_colors!, _depth!, target.Width, target.Height, cast, opacity, radius, bias);
        _colors!.CopyTo(target.Colors);
    }

    /// <summary>Shade a picture that is already in arrays, so that further loops can use it without copying. A depth outside 0 to 1
    /// neither casts nor receives a shadow.</summary>
    /// <inheritdoc cref="Shade(UiOffscreenSurface, Vector2, float, int, float)"/>
    /// <param name="colors">The picture, row by row.</param>
    /// <param name="depth">The depth of each pixel, 0 near and 1 far.</param>
    public void Shade(GpuArray<UiColor> colors, GpuArray<float> depth, int width, int height, Vector2 cast,
        float opacity = .35f, int radius = 2, float bias = 0)
    {
        ArgumentNullException.ThrowIfNull(colors);
        ArgumentNullException.ThrowIfNull(depth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        if (colors.Length != checked(width * height)) throw new ArgumentException("The colors do not fit the size.", nameof(colors));
        if (depth.Length != colors.Length) throw new ArgumentException("The depth does not fit the size.", nameof(depth));
        Check(width, height, cast, opacity, radius, bias);
        if (cast == Vector2.Zero || opacity == 0) return;

        int border = radius + 1, side = radius * 2 + 1;
        int pitch = checked(width + (int)MathF.Ceiling(MathF.Abs(cast.X)) + border * 2);
        int rows = checked(height + (int)MathF.Ceiling(MathF.Abs(cast.Y)) + border * 2);
        int stride = (pitch + 15) >> 4, tiles = checked(stride * ((rows + 15) >> 4));
        float left = border - Math.Min(0, cast.X) + .5f, top = border - Math.Min(0, cast.Y) + .5f;
        float scale = 256 * opacity / (side * side);
        var map = Fit(ref _map, checked(rows * pitch));
        var nearest = Fit(ref _nearest, tiles);
        Gpu.For(map.Length, i => map[i] = 1);
        Gpu.For(nearest.Length, i => nearest[i] = 1);

        // The nearest surface of each shadow texel, and of each tile of 16 x 16 texels.
        Gpu.For(width, height, (x, y) =>
        {
            float z = depth[y * width + x];
            if (!(z >= 0 && z < 1) || colors[y * width + x].Rgba >> 24 == 0) return;
            int u = x + (int)(left + cast.X * (1 - z)), v = y + (int)(top + cast.Y * (1 - z));
            Gpu.Min(map, u + v * pitch, z);
            Gpu.Min(nearest, (u >> 4) + (v >> 4) * stride, z);
        });
        Gpu.For(width, height, (x, y) =>
        {
            uint color = colors[y * width + x].Rgba;
            float z = depth[y * width + x];
            if (color >> 24 == 0 || !(z > 0 && z <= 1)) return;
            int u = x + (int)(left + cast.X * (1 - z)), v = y + (int)(top + cast.Y * (1 - z));
            // One filter footprint spans at most four tiles. Most pixels have nothing nearer in any of them.
            int l = (u - radius) >> 4, r = (u + radius) >> 4, t = ((v - radius) >> 4) * stride, b = ((v + radius) >> 4) * stride;
            float level = z - bias;
            if (nearest[t + l] >= level && nearest[t + r] >= level && nearest[b + l] >= level && nearest[b + r] >= level) return;
            int first = u - radius + (v - radius) * pitch, blocked = 0;
            for (int row = 0; row < side; row++, first += pitch)
                for (int column = 0; column < side; column++)
                    if (map[first + column] < level) blocked++;
            if (blocked == 0) return;
            uint gain = 256 - (uint)(blocked * scale + .5f);
            uint redBlue = ((color & 0xff00ff) * gain + 0x800080 >> 8) & 0xff00ff;
            uint green = ((color & 0xff00) * gain + 0x8000 >> 8) & 0xff00;
            colors[y * width + x] = new(color & 0xff000000 | redBlue | green);
        });
    }

    private static void Check(int width, int height, Vector2 cast, float opacity, int radius, float bias)
    {
        if (!float.IsFinite(cast.X) || !float.IsFinite(cast.Y) || MathF.Abs(cast.X) > width || MathF.Abs(cast.Y) > height)
            throw new ArgumentOutOfRangeException(nameof(cast));
        if (!(opacity is >= 0 and <= 1)) throw new ArgumentOutOfRangeException(nameof(opacity));
        if (!(bias is >= 0 and <= 1)) throw new ArgumentOutOfRangeException(nameof(bias));
        if ((uint)radius > 8) throw new ArgumentOutOfRangeException(nameof(radius));
    }

    private static bool IsNormalized(ReadOnlySpan<float> depth)
    {
        for (; depth.Length >= Vector<float>.Count; depth = depth[Vector<float>.Count..])
        {
            var z = new Vector<float>(depth);
            if (!Vector.GreaterThanOrEqualAll(z, Vector<float>.Zero) || !Vector.LessThanOrEqualAll(z, Vector<float>.One)) return false;
        }
        foreach (float z in depth) if (!(z >= 0 && z <= 1)) return false;
        return true;
    }

    private static GpuArray<T> Fit<T>(ref GpuArray<T>? array, int length) where T : unmanaged
    {
        if (array?.Length == length) return array;
        array?.Dispose();
        return array = new(length);
    }
}
