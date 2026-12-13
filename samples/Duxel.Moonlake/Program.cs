using Duxel.App;
using Duxel.Core;
using Duxel.Game;
using Duxel.Scenes;

bool split = args is ["--split"];
RegattaView? mode = args switch
{
    [] => null,
    ["--2d"] => RegattaView.Chart,
    ["--3d"] or ["--split"] => RegattaView.Chase,
    _ => throw new ArgumentException("Use --2d, --3d, --split or no arguments for the panorama.")
};
DuxelApp.Run(GameWindow.Options(new MoonlakeScreen(mode, split), "Moonlake", 1120, 630));

internal sealed class MoonlakeScreen(RegattaView? mode, bool split) : UiScreen
{
    private readonly MoonlakeScene _scene = new();
    private readonly RegattaRace _race = new();
    private readonly GameInputMap _controls = new();
    private double? _previous;
    public override void Render(UiImmediateContext ui)
    {
        var size = ui.GetMainViewport().Size;
        var area = new UiRect(0, 0, size.X, size.Y);
        var input = _controls.Read(ui, area);
        if (!ui.IsPresentationPass) return;
        var now = ui.GetTime();
        if (mode is { } view)
        {
            if (_race.HasRecording && input.WasPressed(GameButtons.Reset)) _race.Start(RaceMode.Replay);
            else if (_race.Boat.Finished && input.WasPressed(GameButtons.Pointer)) _race.Start(RaceMode.Player);
            var elapsed = Math.Clamp(now - (_previous ?? now), 0, .1);
            if (split) _race.PlaySplit(ui, area, elapsed, input);
            else _race.Play(ui, area, elapsed, view, input);
        }
        else _scene.Draw(ui, area, (float)now);
        _previous = now;
        if (mode is null || !_race.Boat.Finished) DuxelApp.RequestFrame();
    }
}
