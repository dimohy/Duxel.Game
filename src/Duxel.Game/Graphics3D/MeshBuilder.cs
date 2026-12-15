using System.Numerics;
using System.Runtime.InteropServices;
using Duxel.Core;

namespace Duxel.Game;

/// <summary>Builds hard-edged, UV-mapped static geometry in local space.</summary>
public sealed class MeshBuilder
{
    private static readonly UiColor White = new(255, 255, 255);
    private readonly List<UiMeshVertex> _vertices = [];
    private readonly List<uint> _indices = [];

    // UiMeshGeometry owns a snapshot. Reuse staging arrays when rebuilding many chunks.
    internal void Clear()
    {
        _vertices.Clear();
        _indices.Clear();
    }

    internal void Append(UiMeshGeometry geometry, Vector3 translation)
    {
        var offset = (uint)_vertices.Count;
        _vertices.EnsureCapacity(_vertices.Count + geometry.Vertices.Length);
        _indices.EnsureCapacity(_indices.Count + geometry.Indices.Length);
        foreach (ref readonly var vertex in geometry.Vertices)
            _vertices.Add(vertex with { Position = vertex.Position + translation });
        foreach (var index in geometry.Indices) _indices.Add(index + offset);
    }

    public void Triangle(Vector3 a, Vector3 b, Vector3 c, UiColor? tint = null)
    {
        var color = tint ?? White;
        var n = Vector3.Normalize(Vector3.Cross(b - a, c - a));
        var i = (uint)_vertices.Count;
        _vertices.Add(new(a, n, new(0, 1), color));
        _vertices.Add(new(b, n, new(1, 1), color));
        _vertices.Add(new(c, n, new(.5f, 0), color));
        Face(i, i + 1, i + 2);
    }

    public void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, UiColor? tint = null)
    {
        var color = tint ?? White;
        var n = Vector3.Normalize(Vector3.Cross(b - a, c - a));
        var i = (uint)_vertices.Count;
        _vertices.Add(new(a, n, new(0, 1), color));
        _vertices.Add(new(b, n, new(1, 1), color));
        _vertices.Add(new(c, n, new(1, 0), color));
        _vertices.Add(new(d, n, new(0, 0), color));
        Face(i, i + 1, i + 2);
        Face(i + 2, i + 3, i);
    }

    private void Face(uint a, uint b, uint c)
    {
        _indices.Add(a);
        _indices.Add(b);
        _indices.Add(c);
    }

    public UiMeshGeometry Build() => new(CollectionsMarshal.AsSpan(_vertices), CollectionsMarshal.AsSpan(_indices));

    public static UiMeshGeometry Cube()
    {
        var mesh = new MeshBuilder();
        void Side(Vector3 x, Vector3 y)
        {
            var center = Vector3.Cross(x, y);
            mesh.Quad((center - x - y) / 2, (center + x - y) / 2, (center + x + y) / 2, (center - x + y) / 2);
        }
        Side(Vector3.UnitX, Vector3.UnitY);
        Side(-Vector3.UnitX, Vector3.UnitY);
        Side(Vector3.UnitZ, Vector3.UnitX);
        Side(-Vector3.UnitZ, Vector3.UnitX);
        Side(Vector3.UnitY, Vector3.UnitZ);
        Side(-Vector3.UnitY, Vector3.UnitZ);
        return mesh.Build();
    }

    /// <summary>Y axis, unit height and base diameter. Set topScale to zero for a cone.</summary>
    public static UiMeshGeometry Cylinder(int sides = 12, float topScale = 1)
    {
        if (sides is < 3 or > 4096) throw new ArgumentOutOfRangeException(nameof(sides));
        if (!float.IsFinite(topScale) || topScale < 0) throw new ArgumentOutOfRangeException(nameof(topScale));
        var mesh = new MeshBuilder();
        var y = new Vector3(0, .5f, 0);
        Vector3 Rim(int i)
        {
            var a = (i % sides) * (MathF.Tau / sides);
            return new(MathF.Cos(a) * .5f, 0, MathF.Sin(a) * .5f);
        }
        for (int i = 0; i < sides; i++)
        {
            var a = Rim(i);
            var b = Rim(i + 1);
            mesh.Triangle(-y, a - y, b - y);
            if (topScale == 0)
                mesh.Triangle(b - y, a - y, y);
            else
            {
                mesh.Quad(b - y, a - y, a * topScale + y, b * topScale + y);
                mesh.Triangle(y, b * topScale + y, a * topScale + y);
            }
        }
        return mesh.Build();
    }

    /// <summary>Faceted unit-diameter sphere with equal edge lengths.</summary>
    public static UiMeshGeometry Icosahedron()
    {
        const float phi = 1.618034f;
        Vector3[] p = [new(-1, phi, 0), new(1, phi, 0), new(-1, -phi, 0), new(1, -phi, 0),
            new(0, -1, phi), new(0, 1, phi), new(0, -1, -phi), new(0, 1, -phi),
            new(phi, 0, -1), new(phi, 0, 1), new(-phi, 0, -1), new(-phi, 0, 1)];
        for (int i = 0; i < p.Length; i++) p[i] = Vector3.Normalize(p[i]) * .5f;
        int[] f = [0,11,5, 0,5,1, 0,1,7, 0,7,10, 0,10,11, 1,5,9, 5,11,4, 11,10,2, 10,7,6, 7,1,8,
            3,9,4, 3,4,2, 3,2,6, 3,6,8, 3,8,9, 4,9,5, 2,4,11, 6,2,10, 8,6,7, 9,8,1];
        var mesh = new MeshBuilder();
        for (int i = 0; i < f.Length; i += 3) mesh.Triangle(p[f[i]], p[f[i + 1]], p[f[i + 2]]);
        return mesh.Build();
    }

    /// <summary>Ring in XY with a unit centerline radius.</summary>
    public static UiMeshGeometry Torus(int sides = 40, int tubeSides = 6, float radius = .06f)
    {
        if (sides is < 3 or > 1024) throw new ArgumentOutOfRangeException(nameof(sides));
        if (tubeSides is < 3 or > 128) throw new ArgumentOutOfRangeException(nameof(tubeSides));
        if (!(radius > 0 && radius < 1)) throw new ArgumentOutOfRangeException(nameof(radius));
        Vector3 P(int i, int j)
        {
            float a = i % sides * (MathF.Tau / sides), b = j % tubeSides * (MathF.Tau / tubeSides);
            float r = 1 + MathF.Cos(b) * radius;
            return new(MathF.Cos(a) * r, MathF.Sin(a) * r, MathF.Sin(b) * radius);
        }
        var mesh = new MeshBuilder();
        for (int i = 0; i < sides; i++)
            for (int j = 0; j < tubeSides; j++)
                mesh.Quad(P(i, j), P(i + 1, j), P(i + 1, j + 1), P(i, j + 1));
        return mesh.Build();
    }
}
