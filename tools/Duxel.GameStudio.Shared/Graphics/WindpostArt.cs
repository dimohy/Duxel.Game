using System.Numerics;
using Duxel.Core;
using Duxel.Game;
using Duxel.Game.Content;
using Duxel.Scenes;

namespace Duxel.GameStudio;

internal sealed partial class WindpostArt
{
    private static readonly UiMeshGeometry Box = MeshBuilder.Cube();
    private static readonly UiColor White = new(255, 255, 255);
    private static UiColor C(uint rgb) => new((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
    private readonly GltfPose _courier = WindpostAssets.Courier.CreatePose();
    private readonly WindpostScene _scene = new();
    internal MeshBatch Batch => _scene.Batch;

    public void Draw(StudioCanvas canvas, WindpostGame game, Camera3D camera, bool playing)
    {
        float time = (float)game.Seconds;
        _scene.Begin(canvas.Ui, camera, time, WindpostScene.Lighting(camera, time, game.Effects));
        _courier.Sample(time * (playing ? .89f + game.Speed * .032f : 1));
        for (int i = 0; i < game.SpatialTransforms.Length; i++)
        {
            var node = game.Document.Entities[i];
            if (!node.Visible) continue;
            var world = game.SpatialTransforms[i];
            var tint = Material3D.ToVector(node.Tint);
            if (node.Model != null)
            {
                var (pose, textures) = canvas.Model(node);
                pose.Sample(time);
                pose.Draw(Batch, world, textures, tint);
            }
            else if (node.Kind == "Courier")
                _courier.Draw(Batch, Matrix4x4.CreateScale(.86f) * world, tint: tint);
            else if (Enum.TryParse<WindpostProp>(node.Kind, out var prop) && Enum.IsDefined(prop))
            {
                if (prop == WindpostProp.Ring && playing && world.M43 > game.Position.Z) continue;
                _scene.Draw(prop, world, i, node.Tint, game.Next == i);
            }
            else Batch.Draw(Box, world, new(tint, canvas.Texture(node)));
        }
        _scene.End(canvas.Ui);
        if (playing) Navigation(canvas, game, camera);
    }
}
