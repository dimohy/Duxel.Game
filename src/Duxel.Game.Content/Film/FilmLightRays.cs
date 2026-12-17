using System.Numerics;
using Duxel.Core;

namespace Duxel.Game.Content;

internal sealed partial class FilmLighting
{
    private MeshRayScene? _rays;
    private GltfPose? _posed;
    private Func<MeshRayHit, bool>? _alpha;

    private void UpdateTriangles(GltfPose pose)
    {
        _posed = pose;
        var rays = _rays!;
        rays.Begin();
        for (int i = 0; i < _model.Parts.Length; ++i)
        {
            ref readonly var part = ref _model.Parts[i];
            if (part.Material.AlphaCutoff > 0) _alpha ??= Opaque;
            var transform = part.Skin < 0 ? pose.NodeTransforms[part.Node] : Matrix4x4.Identity;
            rays.Add(i, pose.Geometry(i), transform, part.Skin < 0 ? default : pose.Palette(part.Skin));
        }
        rays.End();
    }

    private float Visibility(Vector3 point, Vector3 geometry, Vector3 l, float distance)
    {
        if (Vector3.Dot(l, geometry) <= 0) return 1 - _strength;
        float epsilon = .000003f * MathF.Max(1, point.Length());
        if (distance <= epsilon * 2) return 1;
        var ray = new Ray3D(point + epsilon * geometry, l);
        return _rays!.Occluded(ray, epsilon, distance - epsilon, _alpha) ? 1 - _strength : 1;
    }

    private bool Opaque(MeshRayHit hit)
    {
        ref readonly var part = ref _model.Parts[hit.Part];
        if (part.Material.AlphaCutoff == 0) return true;
        return Pigment(hit, out _).W >= part.Material.AlphaCutoff;
    }

    private Vector4 Pigment(MeshRayHit hit, out Vector2 uv)
    {
        ref readonly var part = ref _model.Parts[hit.Part];
        var mesh = _posed!.Geometry(hit.Part);
        var tri = mesh.Indices.Slice(hit.FirstIndex, 3);
        ref readonly var a = ref mesh.Vertices[(int)tri[0]];
        ref readonly var b = ref mesh.Vertices[(int)tri[1]];
        ref readonly var c = ref mesh.Vertices[(int)tri[2]];
        var st = hit.Coordinates;
        float start = 1 - st.X - st.Y;
        var color = (Material3D.ToVector(a.Color) * start + Material3D.ToVector(b.Color) * st.X +
            Material3D.ToVector(c.Color) * st.Y) * part.Material.Color;
        uv = a.UV * start + b.UV * st.X + c.UV * st.Y;
        return part.Image < 0 ? color : color * _model.Images[part.Image].SampleClamped(uv);
    }
}