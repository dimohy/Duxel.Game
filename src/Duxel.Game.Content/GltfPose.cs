using System.Numerics;
using Duxel.Core;

namespace Duxel.Game.Content;

/// <summary>Mutable per-actor transform and joint state, independent of the immutable model data.</summary>
public sealed class GltfPose
{
    private readonly Matrix4x4[] _world;
    private readonly Matrix4x4[][] _palettes;
    private readonly UiMeshGeometry[] _geometry;
    private readonly float[][] _weights;

    /// <summary>Current local triangles, with morph targets applied before skinning.</summary>
    public UiMeshGeometry Geometry(int part) => _geometry[part];
    public GltfModel Model { get; }
    public ReadOnlySpan<Matrix4x4> NodeTransforms => _world;
    public ReadOnlySpan<Matrix4x4> Palette(int skin) => _palettes[skin];

    internal GltfPose(GltfModel model)
    {
        Model = model;
        _world = new Matrix4x4[model.NodeCount];
        _palettes = model.Skins.Select(joints => new Matrix4x4[joints.Length]).ToArray();
        _geometry = new UiMeshGeometry[model.Parts.Length];
        for (int i = 0; i < _geometry.Length; ++i) _geometry[i] = model.Parts[i].Geometry;
        _weights = model.Morphs.Select(m => new float[m.Rest.Length]).ToArray();
        Sample(0, -1);
    }

    /// <summary>Pass -1 for the rest pose. Non-looping playback holds the last key.</summary>
    public void Sample(float seconds, int clip = 0, bool loop = true)
    {
        if (!float.IsFinite(seconds)) throw new ArgumentOutOfRangeException(nameof(seconds));
        if (clip == 0 && Model.Clips.IsEmpty) clip = -1;
        if (clip < -1 || clip >= Model.Clips.Length) throw new ArgumentOutOfRangeException(nameof(clip));
        float t = 0;
        if (clip >= 0 && Model.Clips[clip].Duration is > 0 and var duration)
        {
            t = loop ? seconds % duration : Math.Clamp(seconds, 0, duration);
            if (t < 0) t += duration;
        }
        for (int i = 0; i < Model.Bones.Length; i++)
        {
            ref readonly var b = ref Model.Bones[i];
            var local = clip >= 0 && Model.Curves[clip][i] is { } track ? track.Sample(t) : b.Rest;
            _world[b.Index] = b.Parent < 0 ? local : local * _world[b.Parent];
        }
        for (int i = 0; i < Model.Morphs.Length; ++i)
        {
            var m = Model.Morphs[i];
            var sample = clip < 0 ? m.Rest : m.Tracks[clip]?.GetPoint(t) ?? m.Rest;
            if (sample.Length != m.Rest.Length) throw new InvalidDataException("Shape weight count changed.");
            if (sample.AsSpan().SequenceEqual(_weights[i])) continue;
            _geometry[m.PartIndex] = GltfModel.Deform(Model.Parts[m.PartIndex], sample);
            sample.AsSpan().CopyTo(_weights[i]);
        }
        for (int i = 0; i < _palettes.Length; i++)
        {
            var skin = Model.Skins[i];
            for (int j = 0; j < skin.Length; j++)
                _palettes[i][j] = skin[j].InverseBind * _world[skin[j].Node];
        }
    }

    /// <summary>Follow the sampled camera, including parent transforms and roll. Preserve the vertical framing
    /// and fit the horizontal field to the output aspect ratio. glTF cameras look down their local -Z axis.</summary>
    public Camera3D Camera(int index, UiRect viewport)
    {
        var camera = Model.Cameras[index];
        var transform = _world[camera.Node];
        var eye = transform.Translation;
        var up = Vector3.TransformNormal(Vector3.UnitY, transform);
        var forward = Vector3.TransformNormal(-Vector3.UnitZ, transform);
        float aspect = viewport.Width / viewport.Height;
        float height = camera.OrthographicHeight;
        var projection = height > 0
            ? Matrix4x4.CreateOrthographic(height * aspect, height, camera.Near, camera.Far)
            : Matrix4x4.CreatePerspectiveFieldOfView(camera.VerticalFov, aspect, camera.Near, camera.Far);
        return new(viewport, eye, eye + forward, up, projection);
    }

    /// <summary>Overlay the active skin joints in the same pixel viewport as the model.
    /// Links join visible joint origins, including those occluded by clothing.</summary>
    public void DrawSkeleton(UiOffscreenSurface target, Camera3D camera, Matrix4x4? world = null)
    {
        var canvas = new FilmCanvas(target);
        var placement = world ?? Matrix4x4.Identity;
        float size = Math.Max(1, Math.Min(camera.Viewport.Width, camera.Viewport.Height) / 320);
        var outline = new UiColor(10, 20, 39, 214);
        var joint = new UiColor(255, 207, 95);
        var link = new UiColor(133, 241, 237);
        bool Project(int node, out Vector2 p)
        {
            bool visible = camera.Project(Vector3.Transform(_world[node].Translation, placement), out var pixel);
            p = new(pixel.X, pixel.Y);
            return visible;
        }
        foreach (var bone in Model.Skeleton)
        {
            if (bone.Parent < 0 || !Project(bone.Parent, out var a) || !Project(bone.Node, out var b)) continue;
            canvas.Line(a, b, 3.7f * size, outline);
            canvas.Line(a, b, 1.6f * size, link);
        }
        foreach (var bone in Model.Skeleton)
        {
            if (!Project(bone.Node, out var p)) continue;
            canvas.Ellipse(p, new(size * 3.2f), outline);
            canvas.Ellipse(p, new(size * 2.2f), joint);
        }
    }

    public void Draw(MeshBatch batch, in Matrix4x4 world, ReadOnlySpan<UiTextureId> textures = default,
        Vector4? tint = null, UiMeshShader? shader = null, float? shadowHeight = null, UiColor? shadowColor = null) =>
        Submit(batch, world, textures, tint, shader, shadowHeight, shadowColor, false);

    internal void DrawFilm(MeshBatch batch, ReadOnlySpan<UiTextureId> textures, bool shadowPass = false) =>
        Submit(batch, Matrix4x4.Identity, textures, null, null, null, null, true, shadowPass);

    private void Submit(MeshBatch batch, in Matrix4x4 world, ReadOnlySpan<UiTextureId> textures,
        Vector4? tint, UiMeshShader? shader, float? shadowHeight, UiColor? shadowColor, bool identifyParts,
        bool shadowPass = false)
    {
        if (textures.Length < Model.Images.Length)
            throw new ArgumentException("Upload each model image before drawing.", nameof(textures));
        for (int i = 0; i < Model.Parts.Length; ++i)
        {
            ref readonly var part = ref Model.Parts[i];
            if (shadowPass && part.CameraOnly) continue;
            var geometry = _geometry[i];
            // The skin already maps to scene space. Applying its mesh node a second time would double the motion.
            var transform = part.Skin >= 0 ? world : _world[part.Node] * world;
            var palette = part.Skin >= 0 ? _palettes[part.Skin] : null;
            var material = part.Material with
            {
                Color = part.Material.Color * (tint ?? Vector4.One),
                Texture = part.Image < 0 ? default : textures[part.Image],
                NormalTexture = part.NormalImage < 0 ? default : textures[part.NormalImage],
                SurfaceIndex = identifyParts ? i : 0,
                Shader = shader ?? part.Material.Shader
            };
            batch.Draw(geometry, transform, material, palette);
            if (shadowHeight is { } height)
                batch.Shadow(geometry, transform, height, shadowColor ?? new UiColor(50, 65, 84),
                    palette, material.Texture, material.AlphaCutoff);
        }
    }
}
