using System.Numerics;
using Duxel.Core;

namespace Duxel.Game;

public enum TerrainBrush { Raise, Lower, Flatten, Smooth }

/// <summary>A square height field with shared, smoothly shaded vertices. Heights use integer centimetres.
/// Collision samples use the same diagonal as the rendered surface.</summary>
public sealed class HeightField
{
    private readonly short[] _samples;
    public int Size { get; }
    public int Side => Size + 1;
    public ReadOnlySpan<short> Centimetres => _samples;

    public HeightField(int size, ReadOnlySpan<short> centimetres = default)
    {
        if (size is < 2 or > 1024) throw new ArgumentOutOfRangeException(nameof(size));
        Size = size;
        if (!centimetres.IsEmpty && centimetres.Length != Side * Side)
            throw new ArgumentException("Expected one sample for every corner.", nameof(centimetres));
        _samples = centimetres.IsEmpty ? new short[Side * Side] : centimetres.ToArray();
    }

    public float Height(float x, float z)
    {
        if (!float.IsFinite(x) || !float.IsFinite(z)) throw new ArgumentOutOfRangeException(nameof(x));
        x = Math.Clamp(x, 0, Size);
        z = Math.Clamp(z, 0, Size);
        int ix = Math.Min((int)x, Size - 1), iz = Math.Min((int)z, Size - 1);
        int i = ix + iz * Side;
        float u = x - ix, v = z - iz;
        int a = _samples[i], b = _samples[i + 1], c = _samples[i + Side], d = _samples[i + Side + 1];
        return (u + v <= 1 ? a + (b - a) * u + (c - a) * v :
            d + (c - d) * (1 - u) + (b - d) * (1 - v)) * .01f;
    }

    /// <summary>Shape the interior, keeping the perimeter unchanged so adjacent tiles share a stable seam.
    /// Amount is metres for raises and cuts, and a blend factor for levelling and smoothing.</summary>
    public int Sculpt(TerrainBrush brush, Vector2 center, float radius, float amount, float target = 0,
        short minimum = short.MinValue, short maximum = short.MaxValue, Func<int, int, bool>? editable = null)
    {
        if (!Enum.IsDefined(brush) || !(center.X >= 0 && center.X <= Size && center.Y >= 0 && center.Y <= Size)
            || !(radius > 0 && radius <= Size) || !(amount > 0 && amount <= 100) || !float.IsFinite(target)
            || minimum > maximum || (brush is TerrainBrush.Flatten or TerrainBrush.Smooth && amount > 1))
            throw new ArgumentOutOfRangeException(nameof(brush));
        var read = brush == TerrainBrush.Smooth ? (short[])_samples.Clone() : _samples;
        int changed = 0;
        int x0 = Math.Max(1, (int)(center.X - radius)), z0 = Math.Max(1, (int)(center.Y - radius));
        int x1 = Math.Min(Size - 1, (int)(center.X + radius)), z1 = Math.Min(Size - 1, (int)(center.Y + radius));
        for (int z = z0; z <= z1; z++)
            for (int x = x0; x <= x1; x++)
            {
                float distance = Vector2.Distance(center, new(x, z)) / radius;
                if (distance >= 1 || editable != null && !editable(x, z)) continue;
                float t = brush == TerrainBrush.Flatten ? Math.Max(0, (distance - .65f) / .35f) : distance;
                float influence = (1 - t * t * (3 - 2 * t)) * amount;
                int i = x + z * Side;
                float original = read[i];
                float delta = brush switch
                {
                    TerrainBrush.Raise => 100,
                    TerrainBrush.Lower => -100,
                    TerrainBrush.Flatten => 100 * target - original,
                    _ => (read[i - 1] + read[i + 1] + read[i - Side] + read[i + Side]) * .25f - original
                };
                short next = (short)Math.Clamp(MathF.Round(original + influence * delta), minimum, maximum);
                if (next == original) continue;
                _samples[i] = next;
                changed++;
            }
        return changed;
    }

    public UiMeshGeometry Mesh(Func<int, int, float, UiColor> color)
    {
        var vertices = new UiMeshVertex[Side * Side];
        var indices = new uint[Size * Size * 6];
        int index = 0;
        for (int z = 0; z <= Size; z++)
            for (int x = 0; x <= Size; x++)
            {
                int i = x + z * Side;
                float height = _samples[i] * .01f;
                var normal = Vector3.Normalize(new Vector3(Height(x - 1, z) - Height(x + 1, z), 2,
                    Height(x, z - 1) - Height(x, z + 1)));
                vertices[i] = new(new(x, height, z), normal, new(x / (float)Size, z / (float)Size), color(x, z, height));
                if (x == Size || z == Size) continue;
                uint a = (uint)i, b = a + 1, c = a + (uint)Side, d = c + 1;
                indices[index++] = a; indices[index++] = c; indices[index++] = b;
                indices[index++] = b; indices[index++] = c; indices[index++] = d;
            }
        return new(vertices, indices);
    }
}
