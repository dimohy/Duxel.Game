using Duxel.Core;

public sealed partial class Game
{
    partial void DrawObjective(UiImmediateContext ui)
    {
        var draw = ui.GetWindowDrawList();
        bool ended = _lost || Won;
        float w = Viewport.Width;
        float width = Math.Min(w - 16, 480);
        if (width < 130 || Viewport.Height < 200) return;
        float x = (w - width) / 2;
        float y = ended ? Viewport.Height * .44f : w >= 1000 ? 20 :
            w > 330 && (!Input.Touch.Enabled || Viewport.Height >= 500) ? 96 : 8;
        int remaining = Math.Max(0, (_time < Dusk ? Dusk : Dawn) - _time + 59) / 60;
        string phase = _time < Dusk ? "DUSK" : "DAWN";
        int fuel = _time < Dusk ? 3 : Math.Max(0, (Dawn - 1 - _time) / Burn);
        string goal = _time switch
        {
            _ when _wall.Count < Required => "Gather 6 blocks, then place 3 to build a wall",
            _ when _stock < fuel => "Gather extra blocks to fuel the beacon",
            < Dusk - 600 => Input.Touch.Enabled ? "Ready   /   Tap … then Sunset" : "Ready   /   P to skip to sunset",
            < Dusk => "Ready for nightfall   /   Keep 3 supplies",
            _ => "Beacon lit   /   Hold out until dawn"
        };
        string title = $"Wall  {_wall.Count} / 3      Supplies  {_stock}      {phase}  {remaining / 60}:{remaining % 60:00}";
        if (ended)
        {
            title = Won ? "RESCUED AT DAWN" : _wall.Count < Required ? "THE WALL FELL" : "THE BEACON WENT DARK";
            goal = Input.Touch.Enabled ? "Tap … to reset or load your save" : "R   New watch      /      F9   Restore save";
        }
        var accent = Rgb(_lost ? 0xff9876U : Won ? 0x86f4d1U : 0xffd783U);
        draw.AddRectFilledRounded(new(x, y, width, 66), Rgb(0x0b2037, 243), ui.WhiteTextureId, 13, Viewport);
        void Text(float top, string value, UiColor color, float font) =>
            ui.DrawTextAligned(new(x + 4, y + top, width - 8, 22), value, color,
                UiItemHorizontalAlign.Center, UiItemVerticalAlign.InkCenter, Math.Min(font, font * (width - 16) / Math.Max(1, ui.CalcTextSize(value, font).X)));
        Text(6, title, accent, 17);
        Text(29, goal, Rgb(0xfff9e8), 14);
        float span = width - 44;
        draw.AddRectFilled(new(x + 22, y + 56, span, 3), Rgb(0x344d62), ui.WhiteTextureId);
        draw.AddRectFilled(new(x + 22, y + 56, span * _time / Dawn, 3), accent, ui.WhiteTextureId);
    }
}
