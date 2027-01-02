using System.Numerics;

namespace Duxel.Game.Content;

internal sealed partial class FilmLighting
{
    private MeshRayScene? _rays;
    private Func<MeshRayHit, bool>? _alpha;

    private void UpdateTriangles(GltfPose pose)
    {
        var rays = _rays;
        rays?.Begin();
        for (int i = 0; i < _model.Parts.Length; ++i)
        {
            ref readonly var part = ref _model.Parts[i];
            bool casts = !part.CameraOnly && rays != null;
            if (!casts && part.AnisotropyStrength <= 0) continue;
            var transform = part.Skin < 0 ? pose.NodeTransforms[part.Node] : Matrix4x4.Identity;
            var joints = part.Skin < 0 ? default : pose.Palette(part.Skin);
            if (casts)
            {
                if (part.Material.AlphaCutoff > 0) _alpha ??= Opaque;
                rays!.Add(i, pose.Geometry(i), transform, joints);
            }
            if (part.AnisotropyStrength > 0)
                UpdateTangents(i, pose.Geometry(i), transform, joints);
        }
        // Only offline frames recorded on a ray-capable adapter can skip the CPU refit.
        // A software query after an automatic fallback still builds the current tree on demand.
        rays?.End(rebuild: false, deferCpuTree: _records && Gpu.SupportsRayQueries);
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
        float cutoff = _surfaces[hit.Part].AlphaCutoff;
        return cutoff == 0 || Pigment(hit, out _).W >= cutoff;
    }
}
