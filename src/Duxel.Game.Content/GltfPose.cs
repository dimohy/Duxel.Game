using System.Numerics;
using Duxel.Core;

namespace Duxel.Game.Content;

/// <summary>Mutable per-actor transform and joint state, independent of the immutable model data.</summary>
public sealed class GltfPose
{
    private readonly Matrix4x4[] _world;
    private readonly Matrix4x4[][] _palettes;
    public GltfModel Model { get; }
    public ReadOnlySpan<Matrix4x4> NodeTransforms => _world;
    public ReadOnlySpan<Matrix4x4> Palette(int skin) => _palettes[skin];

    internal GltfPose(GltfModel model)
    {
        Model = model;
        _world = new Matrix4x4[model.NodeCount];
        _palettes = model.Skins.Select(joints => new Matrix4x4[joints.Length]).ToArray();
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
            var local = clip >= 0 && Model.Curves[clip][i].HasTransformCurves
                ? Model.Curves[clip][i].GetLocalTransform(t).Matrix : b.Rest;
            _world[b.Index] = b.Parent < 0 ? local : local * _world[b.Parent];
        }
        for (int i = 0; i < _palettes.Length; i++)
        {
            var skin = Model.Skins[i];
            for (int j = 0; j < skin.Length; j++)
                _palettes[i][j] = skin[j].InverseBind * _world[skin[j].Node];
        }
    }

    public void Draw(MeshBatch batch, in Matrix4x4 world, ReadOnlySpan<UiTextureId> textures = default,
        Vector4? tint = null, UiMeshShader? shader = null, float? shadowHeight = null, UiColor? shadowColor = null)
    {
        if (textures.Length < Model.Images.Length)
            throw new ArgumentException("Upload each model image before drawing.", nameof(textures));
        foreach (ref readonly var part in Model.Parts)
        {
            // The skin already maps to scene space. Applying its mesh node a second time would double the motion.
            var transform = part.Skin >= 0 ? world : _world[part.Node] * world;
            var palette = part.Skin >= 0 ? _palettes[part.Skin] : null;
            var material = part.Material with
            {
                Color = part.Material.Color * (tint ?? Vector4.One),
                Texture = part.Image < 0 ? default : textures[part.Image],
                Shader = shader ?? part.Material.Shader
            };
            batch.Draw(part.Geometry, transform, material, palette);
            if (shadowHeight is { } height)
                batch.Shadow(part.Geometry, transform, height, shadowColor ?? new UiColor(50, 65, 84),
                    palette, material.Texture, material.AlphaCutoff);
        }
    }
}
