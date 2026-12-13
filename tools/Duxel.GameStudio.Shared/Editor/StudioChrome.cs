using Duxel.Core;

namespace Duxel.GameStudio;

public sealed partial class StudioScreen
{
    private static readonly UiColor Base = new(13, 17, 24), Panel = new(24, 29, 40),
        Surface = new(32, 39, 53), Field = new(17, 22, 31), Edge = new(49, 60, 77),
        Hover = new(50, 61, 82), Active = new(46, 62, 100),
        Text = new(230, 237, 249), Muted = new(157, 174, 198), Dim = new(109, 127, 153),
        Blue = new(127, 173, 255), Mint = new(95, 225, 185), Gold = new(249, 193, 103), Coral = new(255, 128, 122);

    private enum Icon { Play, Pause, Stop, Undo, Redo, New, Open, Save, Plus, Minus, Copy,
        Eye, Hidden, Focus, Move, Scale, Rotate, Arrow, Grid, Search, Key, Expand, Check, Cross, Back, Next }

    private void Label(UiRect r, string label, UiColor color, float size = 14, UiItemHorizontalAlign align = UiItemHorizontalAlign.Left) =>
        _ui.DrawTextAligned(r, label, color, align, UiItemVerticalAlign.Center, size);

    private void Box(UiRect r, UiColor color, float radius = 0)
    {
        if (r.Width <= 0 || r.Height <= 0) return;
        if (radius == 0) _draw.AddRectFilled(r, color, _ui.WhiteTextureId);
        else _draw.AddRectFilledRounded(r, color, _ui.WhiteTextureId, radius, _draw.GetClipRect());
    }

    private void Dot(float x, float y, float radius, UiColor color) =>
        _draw.AddCircleFilled(new(x, y), radius, color, _ui.WhiteTextureId, 18);
    private void Line(float x, float y, float x2, float y2, UiColor color, float weight = 1) =>
        _draw.AddLine(new(x, y), new(x2, y2), color, weight);

    private static bool Contains(UiRect r, UiVector2 p) =>
        p.X >= r.X && p.Y >= r.Y && p.X < r.X + r.Width && p.Y < r.Y + r.Height;
    private bool Over(UiRect r) => !_modal && Contains(r, _mouse);
    private bool Hot(UiRect r, UiMouseCursor cursor = UiMouseCursor.Hand)
    {
        if (!Over(r)) return false;
        _ui.SetMouseCursor(cursor);
        return true;
    }

    private bool Button(UiRect r, string title, Icon? icon = null, bool selected = false, bool enabled = true,
        UiColor? accent = null, bool quiet = false)
    {
        bool hot = enabled && Hot(r);
        if (!quiet || selected || hot) Box(r, hot ? Hover : selected ? Active : Surface, 5);
        var color = !enabled ? Dim : accent ?? (selected ? Blue : hot ? Text : Muted);
        if (icon != null) Glyph(icon.Value, r.X + (title.Length > 0 ? 17 : r.Width / 2), r.Y + r.Height / 2, color);
        if (title.Length > 0)
        {
            if (icon == null) Label(r, title, color, 13, UiItemHorizontalAlign.Center);
            else Label(new(r.X + 31, r.Y, r.Width - 34, r.Height), title, color, 13);
        }
        return hot && _click;
    }

    private void Glyph(Icon icon, float x, float y, UiColor color)
    {
        void L(float a, float b, float c, float d) => Line(x + a, y + b, x + c, y + d, color, 1.6f);
        void R(float a, float b, float w, float h) => _draw.AddRect(new(x + a, y + b, w, h), color, 1, 1.5f);
        void Fill(float a, float b, float w, float h) => Box(new(x + a, y + b, w, h), color, 1);
        UiVector2 P(float a, float b) => new(x + a, y + b);
        switch (icon)
        {
            case Icon.Play: _draw.AddTriangleFilled(P(-5, -7), P(7, 0), P(-5, 7), color); break;
            case Icon.Pause: Fill(-6, -6, 4, 12); Fill(2, -6, 4, 12); break;
            case Icon.Stop: Fill(-6, -6, 12, 12); break;
            case Icon.Undo:
            case Icon.Redo:
                int s = icon == Icon.Undo ? 1 : -1;
                _draw.AddBezierCubic(P(-6 * s, -3), P(8 * s, -6), P(7 * s, 1), P(6 * s, 5), color, 1.6f);
                L(-7 * s, -3, -3 * s, -7); L(-7 * s, -3, -3 * s, 1); break;
            case Icon.New: R(-5, -7, 10, 14); L(-3, 0, 3, 0); L(0, -3, 0, 3); break;
            case Icon.Open: R(-7, -4, 14, 10); R(-7, -6, 6, 2); L(-7, -1, 7, -1); break;
            case Icon.Save: R(-7, -7, 14, 14); R(-4, 1, 8, 6); L(-4, -4, 3, -4); break;
            case Icon.Plus: L(0, -6, 0, 6); L(-6, 0, 6, 0); break;
            case Icon.Minus: L(-6, 0, 6, 0); break;
            case Icon.Copy: R(-3, -3, 9, 10); L(-6, -6, 3, -6); L(-6, -6, -6, 3); break;
            case Icon.Eye:
            case Icon.Hidden:
                _draw.AddBezierCubic(P(-8, 0), P(-4, -7), P(4, -7), P(8, 0), color, 1.35f);
                _draw.AddBezierCubic(P(-8, 0), P(-4, 7), P(4, 7), P(8, 0), color, 1.35f);
                if (icon == Icon.Eye) Dot(x, y, 2.4f, color); else L(-6, -7, 6, 7);
                break;
            case Icon.Focus: _draw.AddCircle(P(0, 0), 5.5f, color, 20, 1.4f); Dot(x, y, 1.5f, color);
                L(-8, 0, -5, 0); L(5, 0, 8, 0); L(0, -8, 0, -5); L(0, 5, 0, 8); break;
            case Icon.Move:
                L(-8, 0, 8, 0); L(0, -8, 0, 8);
                foreach (int i in Signs) { L(-3, 5 * i, 0, 8 * i); L(3, 5 * i, 0, 8 * i); L(5 * i, 3, 8 * i, 0); L(5 * i, -3, 8 * i, 0); }
                break;
            case Icon.Rotate: _draw.AddCircle(P(0, 0), 6, color, 20, 1.6f);
                L(0, -6, -4, -9); L(0, -6, -4, -3); break;
            case Icon.Scale: R(-7, 0, 7, 7); R(2, -7, 5, 5); L(-3, 3, 2, -2); break;
            case Icon.Grid: R(-7, -7, 14, 14); L(0, -7, 0, 7); L(-7, 0, 7, 0); break;
            case Icon.Arrow: L(-4, -2, 0, 2); L(0, 2, 4, -2); break;
            case Icon.Back: L(2, -5, -3, 0); L(-3, 0, 2, 5); break;
            case Icon.Next: L(-2, -5, 3, 0); L(3, 0, -2, 5); break;
            case Icon.Search: _draw.AddCircle(P(-2, -2), 5, color, 20, 1.5f); L(2, 2, 7, 7); break;
            case Icon.Key: _draw.AddQuadFilled(P(-6, 0), P(0, -6), P(6, 0), P(0, 6), color); break;
            case Icon.Expand:
                foreach (int a in Signs) foreach (int b in Signs)
                { L(7 * a, 3 * b, 7 * a, 7 * b); L(3 * a, 7 * b, 7 * a, 7 * b); } break;
            case Icon.Check: L(-6, 0, -2, 4); L(-2, 4, 6, -5); break;
            case Icon.Cross: L(-5, -5, 5, 5); L(5, -5, -5, 5); break;
        }
    }

    private static readonly int[] Signs = [-1, 1];

    private void Header(float width, bool narrow)
    {
        Box(new(0, 0, width, 55), Panel);
        _draw.AddQuadFilled(new(16, 16), new(29, 9), new(44, 17), new(31, 24), Mint);
        _draw.AddQuadFilled(new(16, 19), new(29, 26), new(29, 43), new(16, 35), Blue);
        _draw.AddQuadFilled(new(32, 26), new(44, 20), new(44, 36), new(32, 43), new(107, 103, 234));
        if (width > 565) Label(new(55, 0, 134, 55), "Duxel Studio", Text, 19);
        if (!narrow)
        {
            Line(185, 15, 185, 40, Edge);
            if (Editor.Modified) Dot(201, 27, 3, Gold);
            var title = new UiRect(211, 8, Math.Max(80, width * .5f - 317), 39);
            Label(title, Editor.Document.Name, Muted, 15);
            if (!Playing && Hot(title) && _click) EditTitle();
        }
        float start = Math.Max(53, width / 2 - 85);
        if (Button(new(start, 11, 80, 33), Playing ? "Retry" : "Play", Icon.Play, Playing, accent: Mint))
            TryPlay();
        if (Button(new(start + 84, 11, 38, 33), "", Icon.Pause, Paused, Playing, Gold)) Pause();
        if (Button(new(start + 126, 11, 38, 33), "", Icon.Stop, false, Playing, Coral)) Stop();
        if (width < 760) return;
        float x = width - 281;
        if (Button(new(x, 11, 34, 33), "", Icon.Undo, enabled: !Playing && Editor.CanUndo, quiet: true)) Editor.Undo();
        if (Button(new(x + 36, 11, 34, 33), "", Icon.Redo, enabled: !Playing && Editor.CanRedo, quiet: true)) Editor.Redo();
        Line(x + 80, 15, x + 80, 40, Edge);
        if (Button(new(x + 90, 11, 36, 33), "", Icon.New, enabled: !Playing)) NewScene();
        if (Button(new(x + 130, 11, 36, 33), "", Icon.Open, enabled: !Playing)) AskOpen();
        if (Button(new(x + 170, 11, 72, 33), "Save", Icon.Save, true, !Playing)) Save();
        if (Button(new(x + 243, 11, 25, 33), "", Icon.Arrow, true, !Playing)) Save(true);
    }
}
