using System.Numerics;
using Duxel.Core;
using Duxel.Game;
using static System.MathF;

public sealed partial class Game
{
    private static readonly string[] Swatches = ["Grass", "Chalk", "Coral", "Cedar", "Pine", "Teal", "Amber", "Sand", "Slate"];
    private bool WideTouch => Input.Touch.Enabled && Viewport.Width >= 660;
    private float Pitch => Min(46, (WideTouch ? Viewport.Width - 350 : Viewport.Width) / (Swatches.Length + 1));
    private float BarX => (Viewport.Width - Swatches.Length * Pitch) * .5f;
    private float BarY => Viewport.Height - Pitch - (Input.Touch.Enabled ? WideTouch ? 22 : 180 : 44);

    private int SwatchAt(Vector2 pointer)
    {
        if (pointer.Y < BarY || pointer.Y >= BarY + Pitch || pointer.X < BarX || Pitch <= 0) return -1;
        int index = (int)((pointer.X - BarX) / Pitch);
        return index < Swatches.Length ? index : -1;
    }

    private void Hud(UiImmediateContext ui, VoxelDrawStats stats)
    {
        var draw = ui.GetWindowDrawList();
        float w = Viewport.Width, h = Viewport.Height;
        var panel = Rgb(0x102942, 231);
        var white = Rgb(0xfff9e8);
        var mint = Rgb(0x86f4d1);
        void Box(UiRect rect, UiColor color, float radius = 8) =>
            draw.AddRectFilledRounded(rect, color, ui.WhiteTextureId, radius, Viewport);
        void Label(UiRect r, string text, UiColor color, float size, UiItemHorizontalAlign align = UiItemHorizontalAlign.Left) =>
            ui.DrawTextAligned(r, text, color, align, UiItemVerticalAlign.InkCenter, size);

        if (w > 330 && h > 260 && (!Input.Touch.Enabled || h >= 500 || w >= 1000))
        {
            Box(new(20, 20, 211, 66), panel, 13);
            BlockIcon(draw, 50, 53, 15, _world.Palette[0]);
            Label(new(79, 29, 144, 23), Document.Name.ToUpperInvariant(), white, 21);
            Label(new(79, 56, 145, 17), Input.Touch.Enabled ? _walking ? "Exploring" : "View to explore"
                : _walking ? "Explore   /   Space to jump" : "Build   /   X to explore", mint, 12);
            if (w >= 700)
            {
                Box(new(w - 250, 20, 230, 66), panel, 13);
                Label(new(w - 231, 29, 202, 23), $"{_world.BlockCount:N0} blocks", white, 17);
                Label(new(w - 231, 55, 207, 18), $"{stats.DrawnChunks} chunks     {stats.Quads:N0} quads", mint, 13);
            }
        }

        DrawObjective(ui);
        float pitch = Pitch;
        float x = BarX, top = BarY;
        Box(new(x - 8, top - 8, w - 2 * x + 16, pitch + 16), panel, 13);
        for (int i = 0; i < Swatches.Length; i++)
        {
            var rect = new UiRect(x + i * pitch + 2, top + 2, pitch - 4, pitch - 4);
            Box(rect, i == _choice ? Rgb(0x33626d) : Rgb(0x1d3d59));
            if (i == _choice) draw.AddRect(rect, mint, 8, 2.3f);
            BlockIcon(draw, x + (i + .5f) * pitch, top + pitch * .5f, pitch * .28f, _world.Palette[i]);
        }
        const UiItemHorizontalAlign center = UiItemHorizontalAlign.Center;
        string label = _seconds < _until ? _notice : Input.Touch.Enabled ? Swatches[_choice] + "  ·  " + TouchHelp
            : "Q   ‹   " + Swatches[_choice] + "   ›   E";
        float badge = Min(w - 12, Max(130, ui.CalcTextSize(label, 14).X + 28));
        var tag = new UiRect((w - badge) / 2, top - 48, badge, 30);
        Box(tag, panel, 10);
        float font = Input.Touch.Enabled ? Min(14, 14 * (badge - 12) / Max(1, ui.CalcTextSize(label, 14).X)) : 14;
        Label(tag, label, white, font, center);
        if (!Input.Touch.Enabled && w >= 840)
        {
            var line = new UiRect((w - 790) * .5f, h - 29, 790, 24);
            Box(line, panel, 8);
            Label(line, $"WASD  Move     •     Drag right  Look     •     {Help}     •     {SaveKey} / F9  Save / Load", white, 12, center);
        }
    }

    partial void DrawObjective(UiImmediateContext ui);

    private static void BlockIcon(UiDrawListBuilder draw, float x, float y, float s, VoxelMaterial material)
    {
        UiVector2 P(float a, float b) => new(x + s * a, y + s * b);
        static UiColor Shade(UiColor value, float strength)
        {
            uint c = value.Rgba;
            return new((byte)((c & 255) * strength), (byte)(((c >> 8) & 255) * strength), (byte)(((c >> 16) & 255) * strength));
        }
        draw.AddQuadFilled(P(0, -1.1f), P(1, -.6f), P(0, -.1f), P(-1, -.6f), material.Top);
        draw.AddQuadFilled(P(-1, -.6f), P(0, -.1f), P(0, 1.1f), P(-1, .6f), Shade(material.Side, .91f));
        draw.AddQuadFilled(P(0, -.1f), P(1, -.6f), P(1, .6f), P(0, 1.1f), Shade(material.Side, .68f));
    }
}
