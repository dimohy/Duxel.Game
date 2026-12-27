using System.Numerics;

namespace Duxel.Game.PathTracing;

/// <summary>Smooth random patterns for surfaces, clouds and terrain. They need no picture and never repeat visibly. Loops of
/// <see cref="Gpu"/> can call them.</summary>
public static class SurfaceNoise
{
    /// <summary>Ken Perlin's gradient noise from about -1 to 1. It is zero where all coordinates are whole numbers. One bump is about
    /// one unit wide.</summary>
    public static float Perlin(Vector3 point)
    {
        float fx = MathF.Floor(point.X), fy = MathF.Floor(point.Y), fz = MathF.Floor(point.Z);
        int x = (int)fx, y = (int)fy, z = (int)fz;
        float u = point.X - fx, v = point.Y - fy, w = point.Z - fz, a = Fade(u), b = Fade(v), c = Fade(w);
        float near = Mix(Mix(Slope(x, y, z, u, v, w), Slope(x + 1, y, z, u - 1, v, w), a),
            Mix(Slope(x, y + 1, z, u, v - 1, w), Slope(x + 1, y + 1, z, u - 1, v - 1, w), a), b);
        float far = Mix(Mix(Slope(x, y, z + 1, u, v, w - 1), Slope(x + 1, y, z + 1, u - 1, v, w - 1), a),
            Mix(Slope(x, y + 1, z + 1, u, v - 1, w - 1), Slope(x + 1, y + 1, z + 1, u - 1, v - 1, w - 1), a), b);
        return .982f * Mix(near, far, c);
    }

    /// <summary>Several layers of noise from 0 to 1, mostly near the middle. Every layer has half the size of the one before.</summary>
    /// <param name="layers">More layers add finer detail.</param>
    /// <param name="strength">Of each layer compared with the one before.</param>
    public static float Layers(Vector3 point, int layers = 6, float strength = .5f)
    {
        float sum = 0, all = 0, share = 1, scale = 1;
        for (int i = 0; i < layers; i++)
        {
            sum += share * Perlin(point * scale);
            all += share;
            share *= strength;
            scale *= 2;
        }
        return all > 0 ? .5f * sum / all + .5f : .5f;
    }

    /// <summary>How fast <see cref="Layers"/> rises along each axis, for <see cref="PathMaterial.Bump"/>. Multiply it with the height of
    /// the bumps and with the scale of the point.</summary>
    public static Vector3 Rise(Vector3 point, int layers = 6, float strength = .5f)
    {
        // Small enough for the finest layer.
        float step = .1f / (1 << Math.Clamp(layers - 1, 0, 8));
        Vector3 x = new(step, 0, 0), y = new(0, step, 0), z = new(0, 0, step);
        return new Vector3(Layers(point + x, layers, strength) - Layers(point - x, layers, strength),
            Layers(point + y, layers, strength) - Layers(point - y, layers, strength),
            Layers(point + z, layers, strength) - Layers(point - z, layers, strength)) / (2 * step);
    }

    private static float Fade(float t) => t * t * t * (t * (t * 6 - 15) + 10);

    private static float Mix(float a, float b, float t) => a + (b - a) * t;

    private static float Slope(int x, int y, int z, float u, float v, float w)
    {
        uint hash = Hash((uint)x, (uint)y, (uint)z) & 15;
        float a = hash < 8 ? u : v, b = hash < 4 ? v : hash is 12 or 14 ? u : w;
        return ((hash & 1) == 0 ? a : -a) + ((hash & 2) == 0 ? b : -b);
    }

    /// <summary>The last step of Bob Jenkins' lookup3, which is in the public domain.</summary>
    private static uint Hash(uint a, uint b, uint c)
    {
        const uint start = 0xDEADBEEF + (3 << 2) + 13;
        a += start;
        b += start;
        c += start;
        c = (c ^ b) - Turn(b, 14);
        a = (a ^ c) - Turn(c, 11);
        b = (b ^ a) - Turn(a, 25);
        c = (c ^ b) - Turn(b, 16);
        a = (a ^ c) - Turn(c, 4);
        b = (b ^ a) - Turn(a, 14);
        return (c ^ b) - Turn(b, 24);
    }

    private static uint Turn(uint x, int bits) => (x << bits) | (x >> (32 - bits));
}
