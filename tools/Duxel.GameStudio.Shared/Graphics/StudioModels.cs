using Duxel.Core;
using Duxel.Game.Content;

namespace Duxel.GameStudio;

public sealed partial class StudioCanvas
{
    private sealed record ModelAsset(GltfModel Source, UiTextureId[] Textures, string[] Keys);
    private readonly Dictionary<string, ModelAsset> _models = new(StringComparer.Ordinal);
    private readonly Dictionary<string, GltfPose> _poses = new(StringComparer.Ordinal);

    internal UiTextureId Texture(SceneNode node) =>
        node.Texture is { } path && _files.TryGetValue(path, out var image) ? image.Texture : default;

    private void LoadModels(SceneDocument doc, string folder)
    {
        var pending = new Dictionary<string, ModelAsset>(StringComparer.Ordinal);
        var added = new List<string>();
        try
        {
            foreach (var node in doc.Entities)
            {
                if (node.Model is not { } key || pending.ContainsKey(key)) continue;
                if (folder == _folder && _models.TryGetValue(key, out var found))
                {
                    pending.Add(key, found);
                    continue;
                }
                var full = Path.GetFullPath(key, folder);
                var model = GltfModel.Load(full);
                var textures = new UiTextureId[model.Images.Length];
                var keys = new string[textures.Length];
                for (int i = 0; i < textures.Length; i++)
                {
                    var id = keys[i] = $"model:{full}#{i}";
                    textures[i] = Images.Add(id, model.Images[i]).TextureId;
                    added.Add(id);
                }
                pending.Add(key, new(model, textures, keys));
            }
        }
        catch
        {
            foreach (var id in added) Images.Unload(id);
            throw;
        }
        foreach (var (key, asset) in _models)
            if (!pending.TryGetValue(key, out var value) || value != asset)
                foreach (var id in asset.Keys) Images.Unload(id);
        _models.Clear();
        foreach (var pair in pending) _models.Add(pair.Key, pair.Value);
        _poses.Clear();
    }

    internal (GltfPose Pose, UiTextureId[] Textures) Model(SceneNode node)
    {
        var asset = _models[node.Model!];
        if (!_poses.TryGetValue(node.Name, out var pose)) _poses.Add(node.Name, pose = asset.Source.CreatePose());
        return (pose, asset.Textures);
    }
}
