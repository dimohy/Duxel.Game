using Duxel.Core;
using Duxel.Game.Content;

namespace Duxel.GameStudio;

public sealed partial class StudioScreen
{
    private void ModelAsset(bool create)
    {
        Prompt("Import glTF model", "Path relative to the scene folder (.glb or .gltf)",
            create ? "" : Editor.Selected!.Model ?? "", value =>
            {
                string? path = value.Length == 0 ? null : value.Replace('\\', '/');
                if (create && path == null) throw new InvalidDataException("Choose a glTF model first.");
                var target = (create ? StudioScenes.Aerial("Model", "Model", _focus) : Editor.Selected!) with { Model = path };
                new SceneDocument("Preview", [target with { Parent = null }]) { Duration = Editor.Document.Duration }.Validate();
                if (path != null)
                {
                    if (Path.GetExtension(path).ToLowerInvariant() is not (".gltf" or ".glb"))
                        throw new InvalidDataException("Expected a .gltf or .glb file.");
                    GltfModel.Load(Path.GetFullPath(path, Folder));
                }
                if (create) AddProp("Model", model: path); else Editor.Replace(target);
            });
    }

    private void Thumbnail3D(string kind, UiRect slot)
    {
        float scale = Math.Min(slot.Width, slot.Height) / 32;
        UiVector2 P(float x, float y) => new(slot.X + slot.Width / 2 + (x - 16) * scale, slot.Y + slot.Height / 2 + (y - 16) * scale);
        var brick = new UiColor(255, 96, 63);
        var cream = new UiColor(255, 237, 195);
        var leaf = new UiColor(74, 194, 130);
        var jade = new UiColor(30, 125, 111);
        var sky = new UiColor(171, 224, 248);
        void T(float x, float y, float a, float b, float u, float v, UiColor color) =>
            _draw.AddTriangleFilled(P(x, y), P(a, b), P(u, v), color);
        void R(float x, float y, float w, float h, UiColor color)
        {
            var p = P(x, y);
            Box(new(p.X, p.Y, w * scale, h * scale), color);
        }
        void D(float x, float y, float r, UiColor color) => _draw.AddCircleFilled(P(x, y), r * scale, color, _ui.WhiteTextureId, 12);
        if (kind is "Grove" or "Port" or "Mill")
        {
            T(2, 19, 30, 19, 16, 31, new(107, 114, 157));
            T(2, 19, 19, 20, 16, 31, new(70, 88, 124));
            T(1, 19, 31, 19, 16, 13, leaf);
            T(1, 19, 31, 19, 15, 22, jade);
        }
        switch (kind)
        {
            case "Grove":
                T(16, 2, 9, 17, 23, 17, Mint);
                T(8, 8, 3, 19, 13, 19, leaf);
                T(23, 6, 17, 19, 29, 19, jade);
                R(15, 16, 2, 3, Gold);
                break;
            case "Port":
                R(8, 11, 16, 8, cream);
                R(21, 4, 3, 6, Coral);
                T(16, 3, 5, 12, 27, 12, brick);
                R(14, 13, 4, 6, Active);
                R(9, 14, 3, 3, Blue);
                R(20, 14, 3, 3, Blue);
                break;
            case "Mill":
                R(12, 7, 8, 12, cream);
                T(16, 1, 10, 7, 22, 7, brick);
                _draw.AddLine(P(8, 4), P(24, 17), Gold, scale * 2.6f);
                _draw.AddLine(P(8, 17), P(24, 4), Gold, scale * 2.6f);
                D(16, 10, 2.5f, brick);
                break;
            case "Balloon":
                T(7, 15, 25, 15, 16, 27, brick);
                D(16, 12, 10, brick);
                D(16, 12, 7, cream);
                R(14, 2, 4, 21, brick);
                R(13, 25, 6, 4, Gold);
                break;
            case "Cloud":
                D(8, 18, 6, sky);
                D(17, 14, 8, Text);
                D(24, 18, 6, sky);
                R(7, 17, 18, 7, sky);
                break;
            case "Courier":
                T(0, 10, 16, 15, 11, 20, sky);
                T(32, 10, 16, 15, 21, 20, sky);
                T(16, 16, 10, 26, 22, 26, Blue);
                D(16, 15, 5, cream);
                R(12, 14, 8, 4, brick);
                break;
            case "Ring":
                _draw.AddCircle(P(16, 17), 10 * scale, Gold, 24, scale * 2.5f);
                D(16, 5, 3, cream);
                break;
            default:
                _draw.AddQuadFilled(P(4, 9), P(16, 4), P(28, 9), P(16, 15), Mint);
                _draw.AddQuadFilled(P(4, 9), P(16, 15), P(16, 28), P(4, 21), Blue);
                _draw.AddQuadFilled(P(16, 15), P(28, 9), P(28, 21), P(16, 28), new(120, 110, 253));
                break;
        }
    }
}
