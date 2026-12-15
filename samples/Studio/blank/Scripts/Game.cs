using Duxel.Core;
using Duxel.Game;

public sealed class Game : GameScript
{
    private long _ticks;

    public override void Start() => Input.Touch.Layout = GameTouchLayout.Direct;

    public override bool Update(GameTick tick, GameInput input)
    {
        _ticks++;
        return true;
    }

    public override void Draw(UiImmediateContext ui, UiRect viewport)
    {
        ui.GetWindowDrawList().AddRectFilled(viewport, new UiColor(17, 29, 45), ui.WhiteTextureId);
        ui.DrawTextAligned(viewport, Document.Name, new UiColor(118, 239, 203),
            UiItemHorizontalAlign.Center, UiItemVerticalAlign.InkCenter, 36);
    }

    public override void Observe(IDictionary<string, double> state) => state["ticks"] = _ticks;
}
