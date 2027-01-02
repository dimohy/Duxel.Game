using Duxel.Core;

namespace Duxel.Game;

public sealed partial class MeshBatch
{
    private UiOffscreenSurface? _shadow;
    private UiOffscreenSurface? _layer;

    /// <summary>Submit the same scene as an immediate layer into a full-viewport offline target.
    /// Resolve each non-default handle to stable RGBA8 pixels. Reflection and refraction
    /// images use premultiplied RGB. Ordinary material textures use straight RGB.</summary>
    public void End(UiOffscreenSurface target, double seconds, UiMeshFragmentShader? shader = null,
        Func<UiTextureId, UiImageData>? texture = null) => EndSurface(target, seconds, shader, texture, false, false);

    /// <summary>Filter base color and normals with the same sampler. The shader may run on multiple rows concurrently.</summary>
    public void EndFiltered(UiOffscreenSurface target, double seconds, UiMeshFragmentShader? shader = null,
        Func<UiTextureId, UiImageData>? texture = null) => EndSurface(target, seconds, shader, texture, true, false);

    /// <summary>Build a light-space depth plane from the same posed geometry, including alpha-tested holes.</summary>
    public void EndDepth(UiOffscreenSurface target, Func<UiTextureId, UiImageData>? texture = null) =>
        EndSurface(target, 0, null, texture, true, true);

    private void EndSurface(UiOffscreenSurface target, double seconds, UiMeshFragmentShader? shader,
        Func<UiTextureId, UiImageData>? texture, bool filtered, bool depthOnly)
    {
        if (!_begun) throw new InvalidOperationException("Call Begin first.");
        try
        {
            ArgumentNullException.ThrowIfNull(target);
            if (Camera.Viewport != new UiRect(0, 0, target.Width, target.Height))
                throw new ArgumentException("Use a camera covering the entire offscreen surface.", nameof(target));

            UiImageData? Resolve(UiTextureId id) => id == default ? null :
                texture?.Invoke(id) ?? throw new InvalidOperationException($"Missing pixels for texture {id}.");

            var sun = _view.ShadowMap;
            if (depthOnly && (sun.Enabled || _view.PostEffects.Enabled))
                throw new InvalidOperationException("A depth pass must not include extra views or effects.");
            if (sun.Enabled)
            {
                if (_shadow?.Width != sun.Resolution) _shadow = new(sun.Resolution, sun.Resolution);
                _shadow.Clear(default);
                var light = _view with { ShadowMap = default, ViewProjection = sun.ViewProjection };
                foreach (var (key, index) in _groups)
                {
                    // Older Core versions draw the still-water fallback even in a CPU depth pass.
                    if (key.Water) continue;
                    _shadow.DrawMappedMesh(key.Mesh, light, _buckets[index].Instances.AsSpan(), null, seconds,
                        texture: Resolve(key.Texture), joints: _buckets[index].Joints, bilinear: filtered, depthOnly: true, faces: key.Faces);
                }
            }
            var effects = _view.PostEffects;
            var surface = target;
            if (effects.Enabled)
            {
                if (_layer?.Width != target.Width || _layer.Height != target.Height)
                    _layer = new(target.Width, target.Height);
                surface = _layer;
                target.RgbaPixels.CopyTo(surface.RgbaPixels);
                target.Depth.CopyTo(surface.Depth);
            }
            // The caller may draw its own meshes with a grid on the same surface.
            var previous = surface.LightGrid;
            surface.LightGrid = depthOnly ? default : Lighting.LightGrid;
            try
            {
                foreach (var (key, index) in _groups)
                {
                    if (depthOnly && key.Water) continue;
                    UiNormalMap? relief = !depthOnly && Resolve(key.NormalTexture) is { } map ? new(map, key.NormalScale) : null;
                    // A single floor or backdrop quad can cover the entire frame. With a custom shader,
                    // fragment cost (including shadow and indirect rays) dominates the triangle count.
                    bool parallel = filtered && (shader != null || key.Mesh.Indices.Length >= 4096);
                    surface.DrawMappedMesh(key.Mesh, _view, _buckets[index].Instances.AsSpan(), relief, seconds, shader,
                        Resolve(key.Texture), _buckets[index].Joints, _shadow, parallelRows: parallel,
                        bilinear: filtered, depthOnly: depthOnly, surfaceIndex: key.SurfaceIndex, faces: key.Faces);
                    DrawCalls++;
                }
            }
            finally { surface.LightGrid = previous; }
            if (effects.Enabled) target.ApplyEffects(surface, effects);
        }
        finally { Finish(); }
    }
}
