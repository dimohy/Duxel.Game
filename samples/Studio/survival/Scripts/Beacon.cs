using System.Numerics;
using Duxel.Core;
using Duxel.Game;

public sealed partial class Game
{
    partial void DrawBeacon()
    {
        if (_lost || _time < Dusk || Won) return;
        // Lantern glass and a rotating trail of light above the water.
        var lamp = Material3D.Solid(Rgb(0xffda69), UiMeshShader.Unlit);
        var center = new Vector3(-7.5f, 27.5f, -2.5f);
        var turn = Matrix4x4.CreateRotationY(_time * .012f);
        for (int i = 0; i < 18; i++)
        {
            float size = .75f - i * .029f;
            var model = Matrix4x4.CreateScale(size) * Matrix4x4.CreateTranslation(2.6f + i * 1.22f, 0, 0)
                * turn * Matrix4x4.CreateTranslation(center);
            _batch.Draw(Cube, model, lamp);
        }
    }
}
