using System.Numerics;
using Duxel.Core;

namespace Duxel.Game.Content;

internal sealed partial class FilmLighting
{
    // Only materials using KHR_materials_anisotropy need tangent storage. With no authored
    // tangent, derive the U direction and UV handedness from the current deformed triangle.
    private readonly GpuArray<Vector4> _tangents;

    private void UpdateTangents(int index, UiMeshGeometry mesh, Matrix4x4 world, ReadOnlySpan<Matrix4x4> joints)
    {
        var vertices = mesh.Vertices;
        var indices = mesh.Indices;
        var dst = _tangents.Span[_surfaces[index].Tangent..];
        var authored = _model.Parts[index].Tangents;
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
            return;
        }

        for (int i = 0; i < indices.Length; i += 3)
        {
            ref readonly var a = ref vertices[(int)indices[i]];
            ref readonly var b = ref vertices[(int)indices[i + 1]];
            ref readonly var c = ref vertices[(int)indices[i + 2]];
            var ab = b.UV - a.UV;
            var ac = c.UV - a.UV;
            float det = ab.X * ac.Y - ab.Y * ac.X;
            if (MathF.Abs(det) < 1e-14f) { dst[i / 3] = default; continue; }
            var start = Position(a, world, joints);
            var u = ((Position(b, world, joints) - start) * ac.Y - (Position(c, world, joints) - start) * ab.Y) / det;
            dst[i / 3] = new(u, MathF.Sign(det));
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

    private Lobe Anisotropy(in Sample hit, in Surface surface, float roughness)
    {
        // The rasterizer supplies a position but no primitive index. A local, normal-directed
        // probe recovers the original triangle without depending on perspective or a camera ray.
        if (surface.Anisotropy <= 0 || _rays == null) return default;
        float offset = .000012f * Math.Max(1, hit.Position.Length());
        var ray = new Ray3D(hit.Position + hit.Face * offset, -hit.Face);
        if (!_rays.Intersect(ray, 0, 2 * offset, out var contact) || contact.Part != hit.Surface) return default;
        Vector4 t;
        if (surface.VertexTangents)
        {
            int first = surface.Tangent + contact.FirstIndex;
            var st = contact.Coordinates;
            t = _tangents[first] * (1 - st.X - st.Y) + _tangents[first + 1] * st.X + _tangents[first + 2] * st.Y;
        }
        else t = _tangents[surface.Tangent + contact.FirstIndex / 3];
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
