#:property TargetFramework=net11.0
#:property OutputType=WinExe
#:property PublishAot=false
#:property SelfContained=false
#:package Duxel.Game@0.4.786
#:package Duxel.Windows.App@0.4.786
#:package Duxel.Linux.App@0.4.786

using System.Numerics;
using Duxel.App;
using Duxel.Core;
using Duxel.Game;

using var game = new LightTrail();
DuxelApp.Run(GameWindow.Options(game, "Light Trail", 960, 720));

sealed class Trail : IGameSimulation
{
    public readonly Vector2[] Lights = [new(-3, -2), new(0, -3), new(3, -1), new(2, 2), new(-2, 2)];
    public Vector2 Position;
    public int Collected;

    public bool Update(GameTick tick, GameInput input)
    {
        Position = Vector2.Clamp(Position + input.Move * (4 * tick.DeltaSeconds), new(-4, -3), new(4, 3));
        if (Vector2.DistanceSquared(Position, Lights[Collected]) < .45f) Collected++;
        return Collected < Lights.Length;
    }
}

sealed class LightTrail : UiScreen, IDisposable
{
    private readonly GameSession _session = new(new Trail());
    private readonly GameInputMap _controls = new();
    private readonly MeshBatch _meshes = new();
    private readonly UiMeshGeometry _tile = MeshBuilder.Cube(), _gem = MeshBuilder.Icosahedron();
    private readonly UiMeshGeometry _ring = MeshBuilder.Torus();
    private double? _last;

    public override void Render(UiImmediateContext ui)
    {
        var size = ui.GetMainViewport().Size;
        var area = new UiRect(0, 0, size.X, size.Y);
        var input = _controls.Read(ui, area);
        if (!ui.IsPresentationPass || size.X < 1 || size.Y < 1) return;
        double now = ui.GetTime();
        if (input.WasPressed(GameButtons.Reset)) _session.Load(new Trail());
        _session.Advance(now - (_last ?? now), input);
        _last = now;

        var world = (Trail)_session.Simulation;
        var sky = new UiColor(10, 19, 43);
        var dusk = new UiColor(71, 56, 111);
        ui.GetWindowDrawList().AddRectFilledMultiColor(area, sky, sky, dusk, dusk);
        var camera = Camera3D.Perspective(area, new Vector3(0, 9, 6) * Math.Max(1, 1.15f * size.Y / size.X), default);
        _meshes.Begin(camera, Lighting3D.Daylight);
        for (int z = -3; z <= 3; ++z)
        for (int x = -4; x <= 4; ++x)
        {
            var color = (x + z) % 2 == 0 ? new UiColor(43, 73, 110) : new UiColor(54, 87, 126);
            _meshes.Draw(_tile, Matrix4x4.CreateScale(.97f, .36f, .97f) *
                Matrix4x4.CreateTranslation(x, -.18f, z), Material3D.Solid(color));
        }
        float t = (float)_session.Clock.TimeSeconds;
        for (int i = world.Collected; i < world.Lights.Length; i++)
        {
            bool active = i == world.Collected;
            var color = active ? new UiColor(255, 187, 52) : new UiColor(123, 138, 189);
            var p = world.Lights[i];
            _meshes.Draw(_gem, Matrix4x4.CreateScale(.54f, 1, .54f) * Matrix4x4.CreateRotationY(t * 2) *
                Matrix4x4.CreateTranslation(p.X, .69f + .1f * MathF.Sin(4 * t + i), p.Y), Material3D.Solid(color));
            if (active)
                _meshes.Draw(_ring, Matrix4x4.CreateScale(.57f) * Matrix4x4.CreateRotationX(MathF.PI / 2) *
                    Matrix4x4.CreateTranslation(p.X, .05f, p.Y), Material3D.Solid(color, UiMeshShader.Unlit));
        }
        var player = Matrix4x4.CreateScale(.73f) * Matrix4x4.CreateTranslation(world.Position.X, .4f, world.Position.Y);
        _meshes.Draw(_gem, player, Material3D.Solid(new(78, 255, 212)));
        _meshes.End(ui, "Trail");

        ui.SetCursorScreenPos(new(20, 18));
        ui.TextColored(new(231, 240, 255), _session.Finished
            ? $"Trail complete in {t:F1} s    ·    R to play again"
            : $"LIGHT TRAIL    {world.Collected} / {world.Lights.Length}    ·    WASD or arrows to reach the golden light    ·    R to restart");
        if (!_session.Finished) ui.RequestFrameAt(now + 1d / 120);
    }

    public void Dispose() => _session.Dispose();
}
