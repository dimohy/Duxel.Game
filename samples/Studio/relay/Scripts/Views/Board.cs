using Duxel.Core;
using System.Numerics;
using static System.MathF;

public sealed partial class Game
{
    private (Vector2 Corner, float Size) Layout()
    {
        float available = Viewport.Height - (Input.Touch.Enabled ? 60 : 0);
        float size = Max(1, Min(124, Min(Viewport.Width / (Columns + 2.1f), available / (Rows + 2.3f))));
        return (new((Viewport.Width - Columns * size) * .5f, (available - (Rows - .24f) * size) * .5f), size);
    }

    private static UiColor C(uint rgb, byte alpha = 255) => new((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb, alpha);

    public override void Draw(UiImmediateContext ui, UiRect viewport)
    {
        var draw = ui.GetWindowDrawList();
        var (o, s) = Layout();
        var aqua = C(0x6affc8);
        var gold = Document.Entities.First(n => n.Name == "Selector").Tint;
        var muted = C(0x879fc7);
        var white = C(0xf8f4ff);
        float cx = viewport.Width * .5f;
        float targetY = o.Y + 1.5f * s;
        float right = o.X + Columns * s;
        float pulse = .5f + .5f * Sin(_time * 3);
        UiVector2 P(float x, float y) => new(o.X + x * s, o.Y + y * s);
        void Box(UiRect r, UiColor tint, float radius) =>
            draw.AddRectFilledRounded(r, tint, ui.WhiteTextureId, radius, viewport);
        void Dot(UiVector2 p, float radius, UiColor color) =>
            draw.AddCircleFilled(p, radius * s, color, ui.WhiteTextureId, 28);
        void Text(float x, float y, string caption, float size, UiColor ink, float width = 4) =>
            ui.DrawTextAligned(new(x - width * s * .5f, y - size * s, width * s, size * s * 2), caption, ink,
                UiItemHorizontalAlign.Center, UiItemVerticalAlign.InkCenter, Max(8, size * s));

        draw.AddRectFilledGradient(viewport, new(new(0, 0), new(viewport.Width, viewport.Height),
            C(0x191739), C(0x121832), C(0x102f3f)), ui.WhiteTextureId, viewport);
        draw.AddRectFilledRadialGradient(viewport, new(P(-.65f, 1.5f), s * 3.3f,
            C(0x2689aa, 137), C(0x1c6384, 70), C(0x161641, 0)), ui.WhiteTextureId, viewport);
        for (int i = 0; i < 130; i++)
        {
            float x = i * 5903 % 1013 * viewport.Width / 1013, y = i * i * 19 % 997 * viewport.Height / 997;
            Dot(new(x, y), i % 4 == 0 ? .012f : .007f, C(0x97afef, (byte)(32 + i % 101)));
        }
        Text(cx, o.Y - .78f * s, "SIGNAL GARDEN", .35f, white, 6);
        Text(cx, o.Y - .37f * s, _won ? "Circuit complete" : "Route the current from the sun to the lamp", .16f,
            _won ? aqua : C(0xb6c6e8), 6);
        float bottom = o.Y + Rows * s;
        var panel = new UiRect(o.X - .1f * s, o.Y - .1f * s, (Columns + .2f) * s, (Rows + .2f) * s);
        Box(panel, C(0x0a1027), s * .22f);
        draw.AddRect(panel, C(0x415776), s * .22f, 1.5f);

        for (int i = 0; i < _tiles.Length; i++)
        {
            int x = i % Columns, y = i / Columns;
            var p = P(x + .5f, y + .5f);
            var rect = new UiRect(p.X - s * .47f, p.Y - s * .47f, s * .94f, s * .94f);
            var line = _powered[i] ? aqua : C(0x6e83aa);
            Box(rect, _powered[i] ? C(0x14565a) : C(0x252f52), s * .11f);
            if (Selected == i) draw.AddRect(rect, gold, s * .11f, Max(2, s * .035f));
            for (int dir = 0; dir < 4; dir++)
            {
                if ((_tiles[i] & (1 << dir)) == 0) continue;
                var end = dir switch
                {
                    0 => P(x + .5f, y), 1 => P(x + 1, y + .5f), 2 => P(x + .5f, y + 1), _ => P(x, y + .5f)
                };
                draw.AddLine(p, end, _powered[i] ? C(0x39edb0, 80) : C(0x151e3b), s * .18f);
                draw.AddLine(p, end, line, s * .087f);
            }
            Dot(p, .152f, line);
            Dot(p, .104f, _powered[i] ? C(0x0d5e63) : C(0x1c2847));
            Dot(p, .052f, _powered[i] ? white : muted);
        }

        float left = o.X - .55f * s;
        float endX = right + .55f * s;
        var lamp = _won ? aqua : gold;
        draw.AddLine(new(left, targetY), new(o.X, targetY), aqua, .07f * s);
        draw.AddLine(new(right, targetY), new(endX, targetY), _won ? aqua : muted, .07f * s);
        Dot(new(left, targetY), .32f + .04f * pulse, C(0x66ffc4, 38));
        Dot(new(left, targetY), .2f, aqua);
        Dot(new(left, targetY), .115f, white);
        Dot(new(endX, targetY), .30f, _won ? C(0x66ffc4, 68) : C(0xffcd67, 36));
        Dot(new(endX, targetY), .20f, lamp);
        Dot(new(endX, targetY), .155f, _won ? white : C(0x1a2342));
        Text(left, targetY + .52f * s, "IN", .135f, aqua, 1);
        Text(endX, targetY + .52f * s, "OUT", .135f, lamp, 1);
        Text(cx, bottom + .37f * s, $"{_moves} turns     /     {_count} lit", .18f, _won ? aqua : white);
        Text(cx, bottom + .69f * s, Input.Touch.Enabled ? _won ? "Reset to play again" : "Tap a tile to rotate it"
            : _won ? "Press R to play again" : "Click to rotate    •    Arrows + Space    •    R to reset",
            .144f, muted, 6.6f);
    }
}
