using System.Numerics;
using Duxel.Core;

namespace Duxel.Game.Content;

internal sealed partial class FilmLighting
{
    // Only materials using KHR_materials_anisotropy need tangent storage. With no authored
    // tangent, derive the U direction and UV handedness from the current deformed triangle.
    private readonly Vector4[] _tangents;

    // The published runtime (0.7.11) predates UiMeshFragment.Triangle. Bind once so the
    // same Game assembly also consumes the exact rasterizer coordinates on newer runtimes.
    private delegate (int FirstIndex, Vector2 Coordinates) ReadTriangle(in UiMeshFragment hit);
    private static readonly ReadTriangle? RasterTriangle = typeof(UiMeshFragment).GetProperty("Triangle")?
        .GetMethod!.CreateDelegate<ReadTriangle>();
    private readonly MeshRayScene?[]? _legacyParts;

    private void UpdateTangents(int index, UiMeshGeometry mesh, Matrix4x4 world, ReadOnlySpan<Matrix4x4> joints)
    {
        var vertices = mesh.Vertices;
        var indices = mesh.Indices;
        var dst = _tangents.AsSpan(_surfaces[index].Tangent);
        var authored = _model.Parts[index].Tangents;
        dst = dst[..(authored != null ? indices.Length : indices.Length / 3)];
        if (authored != null)
        {
            for (int i = 0; i < indices.Length; i++)
            {
                int id = (int)indices[i];
                ref readonly var v = ref vertices[id];
                var m = v.Weights == default ? world : v.SkinTransform(joints) * world;
                var t = authored[id];
                var axis = Vector3.TransformNormal(new(t.X, t.Y, t.Z), m);
                dst[i] = new(axis, m.GetDeterminant() < 0 ? -t.W : t.W);
            }
        }
        else for (int i = 0; i < indices.Length; i += 3)
        {
            ref readonly var a = ref vertices[(int)indices[i]];
            ref readonly var b = ref vertices[(int)indices[i + 1]];
            ref readonly var c = ref vertices[(int)indices[i + 2]];
            var ab = b.UV - a.UV;
            var ac = c.UV - a.UV;
            float det = ab.X * ac.Y - ab.Y * ac.X;
            if (MathF.Abs(det) < 1e-14f) { dst[i / 3] = default; continue; }
            var transform = a.Weights == default ? world : a.SkinTransform(joints) * world;
            var start = Vector3.Transform(a.Position, transform);
            var u = ((Position(b, world, joints) - start) * ac.Y - (Position(c, world, joints) - start) * ab.Y) / det;
            dst[i / 3] = new(u, transform.GetDeterminant() < 0 ? -MathF.Sign(det) : MathF.Sign(det));
        }

        if (_legacyParts != null)
        {
            // Uniform grain needs no lookup. Otherwise restrict the compatibility lookup to
            // this part so nearby surfaces and camera-only meshes never affect one another.
            if (dst.IsEmpty || !dst.ContainsAnyExcept(dst[0])) _legacyParts[index] = null;
            else
            {
                var part = _legacyParts[index] ??= new MeshRayScene();
                part.Begin();
                part.Add(index, mesh, world, joints);
                part.End();
            }
        }

        static Vector3 Position(in UiMeshVertex vertex, Matrix4x4 transform, ReadOnlySpan<Matrix4x4> palette) =>
            Vector3.Transform(vertex.Position, vertex.Weights == default ? transform : vertex.SkinTransform(palette) * transform);
    }

    private readonly struct Lobe(Vector3 axis, float stretch, float convertedRoughness = 0)
    {
        public readonly Vector3 Axis = axis;
        public readonly float Stretch = stretch;
        public readonly float ConvertedRoughness = convertedRoughness;

        // alpha along the authored direction increases towards 1 with squared strength.
        public float Mask(Vector3 direction, float cosine, float alpha)
        {
            float d = Vector3.Dot(Axis, direction);
            float a = alpha + (1 - alpha) * Stretch;
            return MathF.Sqrt(cosine * cosine * (1 - alpha * alpha) + alpha * alpha + d * d * (a * a - alpha * alpha));
        }

        public float Distribution(Vector3 half, Vector3 normal, float nh, float alpha)
        {
            float t = Vector3.Dot(Axis, half);
            float b = Vector3.Dot(Vector3.Cross(normal, Axis), half);
            float a = alpha + (1 - alpha) * Stretch;
            float denominator = t * t / (a * a) + b * b / (alpha * alpha) + nh * nh;
            return 1 / Math.Max(1e-12f, a * alpha * denominator * denominator);
        }

        public Vector3 StretchVector(Vector3 v, float alpha) =>
            Axis * ((1 - alpha) * Stretch * Vector3.Dot(v, Axis));
    }

    private Vector4 Tangent(in UiMeshFragment hit)
    {
        ref readonly var surface = ref _surfaces[hit.SurfaceIndex];
        if (surface.Anisotropy <= 0) return default;
        int first;
        Vector2 st;
        if (RasterTriangle != null)
            (first, st) = RasterTriangle(hit);
        else
        {
            if (_legacyParts![hit.SurfaceIndex] is not { } part) return _tangents[surface.Tangent];
            float offset = .000012f * Math.Max(1, hit.Position.Length());
            var ray = new Ray3D(hit.Position + hit.FaceNormal * offset, -hit.FaceNormal);
            if (!part.Intersect(ray, 0, 2 * offset, out var contact)) return default;
            first = contact.FirstIndex;
            st = contact.Coordinates;
        }
        if (!surface.VertexTangents) return _tangents[surface.Tangent + first / 3];
        first += surface.Tangent;
        return _tangents[first] * (1 - st.X - st.Y) + _tangents[first + 1] * st.X + _tangents[first + 2] * st.Y;
    }

    private Lobe Anisotropy(in Sample hit, in Surface surface, float roughness, Vector4 t)
    {
        if (surface.Anisotropy <= 0) return default;
        var n = hit.Normal;
        var axis = new Vector3(t.X, t.Y, t.Z);
        axis -= n * Vector3.Dot(axis, n);
        if (axis.LengthSquared() < 1e-16f) return default;
        axis = Vector3.Normalize(axis);
        var r = surface.Rotation;
        float strength = surface.Anisotropy;
        if (surface.DirectionMap >= 0)
        {
            var texel = Texture(surface.DirectionMap, hit.UV);
            var xy = new Vector2(texel.X, texel.Y) * 2 - Vector2.One;
            if (xy.LengthSquared() < 1e-10f) return default;
            xy = Vector2.Normalize(xy);
            r = new(r.X * xy.X - r.Y * xy.Y, r.Y * xy.X + r.X * xy.Y);
            strength *= texel.Z;
        }
        var direction = axis * r.X + Vector3.Cross(n, axis) * (t.W < 0 ? -r.Y : r.Y);
        if (!surface.CyclesAnisotropy) return new(direction, strength * strength);

        // Principled changes both GGX widths, glTF widens only the tangent. Solve for
        // glTF's base alpha and blend so direct lighting and reflected rays use the same lobe.
        float aspect = MathF.Sqrt(1 - .9f * Math.Clamp(strength, 0, 1));
        float alpha = roughness * roughness;
        float narrow = Math.Min(1, alpha * aspect);
        float wide = Math.Min(1, alpha / aspect);
        float blend = narrow < 1 ? (wide - narrow) / (1 - narrow) : 0;
        return new(direction, blend, MathF.Sqrt(narrow));
    }
}
