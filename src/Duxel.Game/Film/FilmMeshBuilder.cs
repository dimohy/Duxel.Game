using System.Numerics;
using System.Runtime.InteropServices;
using Duxel.Core;
using static System.MathF;
using static System.Numerics.Vector3;

namespace Duxel.Game;

/// <summary>Surface responses for the built-in film shader. Colors are display-referred RGB.</summary>
public enum FilmMaterial { Matte, Skin, Hair, Fabric, Metal, Luminous, Fur, Leather, Lacquer }

/// <summary>Build smooth, tinted surfaces with an optional rigid or two-joint binding.
/// A mesh can contain many types of material. For the film shader UV.X = material * 2 + section,
/// UV.Y = length. Section and length are normalized. Geometry may be kept across frames.</summary>
public sealed class FilmMeshBuilder
{
    private readonly List<UiMeshVertex> _vertices = [];
    private readonly List<uint> _indices = [];
    public FilmMaterial Material { get; set; }
    public byte? Joint { get; set; }
    public byte Follow { get; set; }
    public int TriangleCount => _indices.Count / 3;

    public UiMeshGeometry Build() => new(CollectionsMarshal.AsSpan(_vertices), CollectionsMarshal.AsSpan(_indices));

    /// <summary>Include an untextured surface with the current material and an RGB tint.
    /// Positions, normals and all four skin weights stay in the source mesh's coordinate system.
    /// Use a common joint palette for all skinned parts in the same draw.</summary>
    public void Append(UiMeshGeometry mesh, uint rgb = 0xffffff)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        if (!Enum.IsDefined(Material)) throw new ArgumentOutOfRangeException(nameof(Material));
        int start = _vertices.Count;
        _vertices.EnsureCapacity(checked(start + mesh.Vertices.Length));
        _indices.EnsureCapacity(checked(_indices.Count + mesh.Indices.Length));
        float id = 2 * (int)Material;
        foreach (ref readonly var v in mesh.Vertices)
        {
            uint c = v.Color.Rgba;
            var color = new UiColor(Modulate(c, rgb >> 16), Modulate(c >> 8, rgb >> 8),
                Modulate(c >> 16, rgb), (byte)(c >> 24));
            var uv = new Vector2(id + Math.Clamp(v.UV.X, 0, 1), v.UV.Y);
            _vertices.Add(v with { Color = color, UV = uv });
        }
        foreach (uint index in mesh.Indices) _indices.Add((uint)start + index);

        static byte Modulate(uint a, uint b) => (byte)(((a & 255) * (b & 255) + 127) / 255);
    }

    public void Clear()
    {
        _vertices.Clear();
        _indices.Clear();
        (Material, Joint, Follow) = (default, null, 0);
    }

    /// <summary>Closed sections use an angle in [0, 2π). Open sections use [0,1].
    /// The second argument runs from 0 to 1 along the surface. A weight blends Joint to Follow.</summary>
    public void Patch(int rings, int sides, Func<float, float, Vector3> position, uint rgb,
        Func<float, float, float>? shading = null, Func<float, float>? weight = null, bool closed = true)
    {
        ArgumentNullException.ThrowIfNull(position);
        ArgumentOutOfRangeException.ThrowIfLessThan(rings, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(sides, closed ? 3 : 1);
        if (!Enum.IsDefined(Material)) throw new ArgumentOutOfRangeException(nameof(Material));
        if (weight != null && !Joint.HasValue) throw new InvalidOperationException("Bind a joint before setting weights.");
        int offset = _vertices.Count;
        int stride = checked(sides + 1);
        int end = checked(offset + (rings + 1) * stride);
        int indices = checked(_indices.Count + rings * sides * 6);
        _vertices.EnsureCapacity(end);
        _indices.EnsureCapacity(indices);
        uint joints = (uint)(Joint.GetValueOrDefault() | Follow << 8);
        float id = 2 * (int)Material;
        try
        {
            for (int j = 0; j <= rings; j++)
            {
                float v = (float)j / rings;
                float w = weight?.Invoke(v) ?? 0;
                if (!(w is >= 0 and <= 1)) throw new ArgumentOutOfRangeException(nameof(weight));
                for (int i = 0; i < stride; i++)
                {
                    // Duplicate the seam with different UV coordinates but identical positions and normals.
                    if (closed && i == sides)
                    {
                        _vertices.Add(_vertices[^sides] with { UV = new(id + 1, v) });
                        continue;
                    }
                    float t = (float)i / sides;
                    float u = closed ? t * MathF.Tau : t;
                    var tint = Ink(rgb, shading?.Invoke(u, v) ?? 1);
                    _vertices.Add(new(position(u, v), UnitZ, new(id + t, v), tint, joints,
                        Joint.HasValue ? new(1 - w, w, 0, 0) : default));
                }
            }
        }
        catch
        {
            _vertices.RemoveRange(offset, _vertices.Count - offset);
            throw;
        }
        var points = CollectionsMarshal.AsSpan(_vertices);
        for (int j = 0; j <= rings; j++)
        for (int i = 0; i < stride; i++)
        {
            int k = offset + j * stride + i;
            int left = i > 0 ? k - 1 : closed ? k + sides - 1 : k;
            int right = i < sides ? k + 1 : closed ? k - sides + 1 : k;
            var a = points[right].Position - points[left].Position;
            var b = points[j == rings ? k : k + stride].Position - points[j == 0 ? k : k - stride].Position;
            var n = Cross(a, b);
            points[k] = points[k] with { Normal = n.LengthSquared() > 1e-22f ? Normalize(n) : UnitY };
            if (j == rings || i == sides) continue;
            _indices.Add((uint)k);
            _indices.Add((uint)(k + 1));
            _indices.Add((uint)(k + stride));
            _indices.Add((uint)(k + 1));
            _indices.Add((uint)(k + stride + 1));
            _indices.Add((uint)(k + stride));
        }
    }

    public void Oval(Vector3 center, Vector3 radii, uint rgb, float tilt = 0, int rings = 18, int sides = 28)
    {
        if (!(radii.X > 0 && radii.Y > 0 && radii.Z > 0)) throw new ArgumentOutOfRangeException(nameof(radii));
        var spin = Matrix4x4.CreateRotationZ(tilt);
        Patch(rings, sides, (u, v) =>
        {
            float a = (v - .5f) * (PI - .0002f);
            return center + TransformNormal(new Vector3(Sin(u) * Cos(a), Sin(a), Cos(u) * Cos(a)) * radii, spin);
        }, rgb);
    }

    /// <summary>Transport an elliptical section along a spine. Pleats follow its length, even around bends.</summary>
    public void Sweep(Func<float, Vector3> spine, Func<float, Vector2> section, uint rgb,
        int rings = 20, int sides = 12, float pleat = 0, int folds = 8, Func<float, float>? weight = null)
    {
        ArgumentNullException.ThrowIfNull(spine);
        ArgumentNullException.ThrowIfNull(section);
        if (!(Abs(pleat) < .75f) || folds < 1) throw new ArgumentOutOfRangeException(nameof(pleat));
        Vector3 p = default, axis = UnitZ, tangent = default;
        Vector2 size = default;
        Patch(rings, sides, (u, v) =>
        {
            if (u == 0)
            {
                p = spine(v);
                size = section(v);
                if (!(size.X >= 0 && size.Y >= 0)) throw new ArgumentOutOfRangeException(nameof(section));
                float delta = .5f / rings;
                var direction = spine(Min(1, v + delta)) - spine(Max(0, v - delta));
                if (!(direction.LengthSquared() > 1e-20f))
                    throw new ArgumentException($"Stationary spine at {v}.", nameof(spine));
                var along = Normalize(direction);
                if (Abs(Dot(axis, along)) > .999f) axis = Abs(along.X) < .8f ? UnitX : UnitY;
                tangent = Normalize(Cross(along, axis));
                axis = Cross(tangent, along);
            }
            float wave = u * folds + .32f * Sin(13 * v + u * 3);
            float pinch = 1 + pleat * (Cos(wave) - .32f * Cos(2 * wave));
            return p + pinch * (tangent * (Sin(u) * size.X) + axis * (Cos(u) * size.Y));
        }, rgb, (u, v) => 1 + pleat * Cos(u * folds + .32f * Sin(13 * v + u * 3)), weight);
    }

    public static Vector3 Bezier(Vector3 a, Vector3 b, Vector3 c, Vector3 d, float t)
    {
        float u = 1 - t;
        return u * u * u * a + 3 * u * t * (u * b + t * c) + t * t * t * d;
    }

    public static UiColor Ink(uint rgb, float brightness = 1) => new(
        (byte)Math.Clamp((rgb >> 16 & 255) * brightness, 0, 255),
        (byte)Math.Clamp((rgb >> 8 & 255) * brightness, 0, 255),
        (byte)Math.Clamp((rgb & 255) * brightness, 0, 255));
}
