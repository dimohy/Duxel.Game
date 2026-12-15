using System.Numerics;
using Duxel.Core;

namespace Duxel.Game;

public sealed partial class GameTouchControls
{
    private const int DirectButtons = 3;
    private const float Inset = 14, Gap = 8;
    private static readonly UiColor Ink = new(13, 36, 46, 214), Mint = new(138, 246, 206),
        Cream = new(255, 250, 232), Gold = new(255, 210, 105), Frame = new(198, 243, 231, 128);
    private float Radius => Math.Clamp(MathF.Min(_bounds.Width, _bounds.Height) * .145f, 42, 66);
    private Vector2 StickCenter => new(Inset + Radius, _bounds.Height - Radius - Inset - 6);
    private int Count => _layout.Buttons.Count;
    private int InlineCount => !_layout.Movement && Count == DirectButtons + 1 ? Count : DirectButtons;
    private int Columns => Math.Min(4, Math.Max(2, (int)(_bounds.Width / 104)));
    private int Rows => (Count - DirectButtons + Columns - 1) / Columns;
    private float CellWidth => MathF.Min(116, (_bounds.Width - 2 * Inset - Gap) / Columns);
    private float CellHeight => MathF.Min(58, (_bounds.Height - 2 * Inset - Gap) / Math.Max(1, Rows));
    private UiRect TrayBounds => new((_bounds.Width - CellWidth * Columns - Gap) / 2,
        (_bounds.Height - CellHeight * Rows - Gap) / 2, CellWidth * Columns + Gap, CellHeight * Rows + Gap);

    // One calculation for drawing and hit testing, including after rotation.
    private UiRect ButtonBounds(int index)
    {
        if (_tray)
        {
            int n = index - DirectButtons;
            return new(TrayBounds.X + Gap + n % Columns * CellWidth, TrayBounds.Y + Gap + n / Columns * CellHeight,
                CellWidth - Gap, CellHeight - Gap);
        }
        if (!_layout.Movement)
        {
            float width = MathF.Min(124, (_bounds.Width - Inset * 2 + Gap) / Math.Min(Count, DirectButtons + 1));
            return new(_bounds.Width - Inset + Gap - width * (index + 1), _bounds.Height - Inset - 46, width - Gap, 46);
        }
        float edge = Math.Clamp(Radius, 46, 60);
        float right = _bounds.Width - Inset - edge;
        float bottom = _bounds.Height - Inset - 6 - edge;
        return index switch
        {
            0 => new(right - 8, bottom - 8, edge + 8, edge + 8),
            1 => new(right - edge - Gap - 8, bottom, edge, edge),
            2 => new(right, bottom - edge - Gap - 8, edge, edge),
            _ => new(right - edge - Gap - 8, bottom - edge - Gap - 8, edge, edge)
        };
    }

    private int HitTest(Vector2 point)
    {
        int start = _tray ? DirectButtons : 0, end = _tray ? Count : Math.Min(Count, DirectButtons + 1);
        for (int i = start; i < end; i++)
        {
            var r = ButtonBounds(i);
            if (point.X >= r.X && point.X < r.X + r.Width && point.Y >= r.Y && point.Y < r.Y + r.Height)
                return !_tray && i == InlineCount ? More : i;
        }
        if (_tray) return Dismiss;
        if (_layout.Movement && Vector2.DistanceSquared(StickCenter, point) <= (Radius + 12) * (Radius + 12))
            return Stick;
        return Look;
    }

    public void Draw(UiImmediateContext ui)
    {
        if (!Enabled || !ui.IsPresentationPass || !_layout.Movement && Count == 0) return;
        var draw = ui.GetWindowDrawList();
        var white = ui.WhiteTextureId;
        if (_layout.Font != null) ui.PushDirectTextFontPaths(_layout.Font);
        try
        {
            if (_tray)
            {
                draw.AddRectFilled(_bounds, new UiColor(6, 23, 33, 99), white);
                draw.AddRectFilledRounded(TrayBounds, new UiColor(15, 42, 50, 248), white, 18, _bounds);
            }
            else if (_layout.Movement)
            {
                var center = StickCenter;
                float radius = Radius;
                Disc(center, radius + 1.5f, Frame);
                Disc(center, radius, Ink);
                for (int i = 0; i < 4; i++)
                {
                    var axis = i switch { 0 => -Vector2.UnitY, 1 => Vector2.UnitX, 2 => Vector2.UnitY, _ => -Vector2.UnitX };
                    Disc(center + axis * (radius - 9), 3, i == 0 ? Mint : Frame);
                }
                var knob = center + _move * (radius * .62f);
                Disc(knob, radius * .425f, _sprint && _stick != null && _layout.Sprint != 0 ? Gold : Mint);
                Disc(knob, radius * .325f, new UiColor(42, 146, 140));
            }
            int end = _tray ? Count : Math.Min(Count, DirectButtons + 1);
            for (int i = _tray ? DirectButtons : 0; i < end; ++i)
            {
                bool more = !_tray && i == InlineCount, main = i == 0;
                var bounds = ButtonBounds(i);
                bool down = false;
                foreach (var contact in _contacts.Values)
                    if (contact.Control == (more ? More : i)) { down = true; break; }
                float round = _layout.Movement && !_tray ? bounds.Height / 2 : 12;
                draw.AddRectFilledRounded(bounds, down || main ? Gold : Frame, white, round, _bounds);
                var inner = new UiRect(bounds.X + 1.5f, bounds.Y + 1.5f, bounds.Width - 3, bounds.Height - 3);
                draw.AddRectFilledRounded(inner, down ? Mint : main ? Gold : Ink, white, round - 1.5f, _bounds);
                if (more)
                {
                    for (int n = -1; n <= 1; n++)
                        Disc(new(bounds.X + bounds.Width / 2 + 9 * n, bounds.Y + bounds.Height / 2), 2.8f, down ? Ink : Mint);
                    continue;
                }
                string label = _layout.Buttons[i].Label;
                float size = main ? 17 : 15;
                float measured = ui.CalcTextSize(label, size).X;
                if (measured > inner.Width - 8) size *= (inner.Width - 8) / measured;
                ui.DrawTextAligned(inner, label, main || down ? Ink : Cream,
                    UiItemHorizontalAlign.Center, UiItemVerticalAlign.InkCenter, size);
            }
        }
        finally { if (_layout.Font != null) ui.PopDirectTextFontPaths(); }

        void Disc(Vector2 p, float radius, UiColor color) =>
            draw.AddCircleFilled(new(p.X, p.Y), radius, color, white, radius > 8 ? 36 : 12);
    }
}
