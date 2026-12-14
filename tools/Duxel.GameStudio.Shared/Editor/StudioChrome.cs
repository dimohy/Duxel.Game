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
        Eye, Hidden, Focus, Move, Scale, Rotate, Arrow, Grid, Search, Key, Expand, Check, Cross, Back, Next, Web }

    // PushFontSize takes an explicit logical size. Respect the user's text scale first,
    // then shrink only captions which would collide with their neighbours.
    private (float Size, float Width) CaptionSize(string text, float size, float width, float height)
    {
        float target = Math.Clamp(size * _ui.TextScale, size, Math.Max(size, height - 5));
        float advance = _ui.CalcTextSize(text, target).X;
        if (advance <= width) return (target, advance);
        float minimum = Math.Min(size, 11);
        float fit = Math.Max(minimum, MathF.Floor(target * width / advance * 2) * .5f);
        return (fit, _ui.CalcTextSize(text, fit).X);
    }

    private void Label(UiRect r, string label, UiColor color, float size = 14, UiItemHorizontalAlign align = UiItemHorizontalAlign.Left)
    {
        if (label.Length == 0 || r.Width <= 0 || r.Height <= 0) return;
        if (_ui.TextScale > 1 || r.Width < 95)
            size = CaptionSize(label, size, r.Width - 2, r.Height).Size;
        _ui.DrawTextAligned(r, label, color, align, UiItemVerticalAlign.InkCenter, size);
    }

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
    private bool Over(UiRect r) => !_modal && Contains(r, _mouse) && Contains(_draw.GetClipRect(), _mouse);
    private bool Hot(UiRect r, UiMouseCursor cursor = UiMouseCursor.Hand)
    {
        if (!Over(r)) return false;
        _ui.SetMouseCursor(cursor);
        return true;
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
            case Icon.Web:
                _draw.AddCircle(P(0, 0), 7, color, 20, 1.5f);
                _draw.AddBezierCubic(P(0, -7), P(-4, -5), P(-4, 5), P(0, 7), color, 1.3f);
                _draw.AddBezierCubic(P(0, -7), P(4, -5), P(4, 5), P(0, 7), color, 1.3f);
                L(-7, 0, 7, 0);
                break;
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
        if (width >= 238 && _ui.TryGetWindowIcon(out var icon))
        {
            icon.Prepare(_ui, UiImageEffects.Default);
            _draw.AddImage(icon.TextureId, new(10, 8), new(50, 48), new(0, 0), new(1, 1), StudioCanvas.White);
        }
        if (width > 565 && (ActiveProject == null || width >= 640)) Label(new(55, 0, 118, 55), "Duxel Studio", Text, 19);
        if (width < 118) return;
        float start = MathF.Round(Math.Max(width >= 238 ? 53 : 5, width / 2 - 82));
        bool compact = width < 182;
        float run = compact ? 33 : 80;
        if (compact) start = MathF.Round((width - 107) * .5f);
        if (ActiveProject is { } project)
        {
            compact = width < 330;
            run = compact ? 33 : 80;
            float native = width < 185 ? 40 : 86, web = compact ? 33 : 76;
            float group = run + native + web + 8;
            float end = width - (width >= 760 ? 290 : width >= 580 ? 200 : width >= 420 ? 116 : 2);
            start = MathF.Round(Math.Clamp((width - group) * .5f, width >= 238 ? 54 : 2, end - group));
            if (Button(new(start, 11, run, 33), compact ? "" : "Run", Icon.Play,
                enabled: !project.Busy, action: "Run C# project", hint: "Run trusted C# in a separate window  ·  F5", primary: true))
                TryPlay();
            if (Button(new(start + run + 4, 11, native, 33), width < 185 ? "AOT" : "NativeAOT",
                enabled: !project.Busy, action: "Publish NativeAOT", hint: "Compile this trusted C# project to a native player"))
                ProjectAction(StudioProjectAction.Publish);
            if (Button(new(start + run + native + 8, 11, web, 33), compact ? "" : "Web", Icon.Web,
                enabled: !project.Busy, action: "Publish WebAssembly", hint: "Build HTML + WebAssembly and open a local preview"))
                ProjectAction(StudioProjectAction.Web);
        }
        else
        {
            if (Button(new(start, 11, run, 33), compact ? "" : Playing ? "Retry" : "Play", Icon.Play,
                action: "Run scene", hint: Playing ? "Restart scene  ·  R" : "Play scene  ·  F5", primary: true))
                TryPlay();
            float cell = compact ? 33 : 38;
            if (Button(new(start + run + 4, 11, cell, 33), "", Icon.Pause, Paused, Playing, Gold,
                action: "Pause", hint: Paused ? "Resume  ·  P" : "Pause  ·  P")) Pause();
            if (Button(new(start + run + cell + 8, 11, cell, 33), "", Icon.Stop, false, Playing, Coral,
                action: "Stop", hint: "Stop  ·  Esc")) Stop();
        }

        if (!narrow)
        {
            Line(185, 15, 185, 40, Edge);
            if (Editor.Modified || ScriptModified) Dot(201, 27, 3, Gold);
            var title = new UiRect(205, 10, start - 220, 35);
            var edit = Interact(title, "Edit scene name", !Playing && !EditingCode, cursor: UiMouseCursor.TextInput);
            FrameControl(title, edit, quiet: true);
            Label(new(title.X + 6, title.Y, title.Width - 12, title.Height), Editor.Document.Name, Muted, 15);
            if (edit.Activated) EditTitle();
        }

        float x = width - 286;
        if (width >= 760)
        {
            var history = CurrentHistory;
            if (Button(new(x, 11, 34, 33), "", Icon.Undo, enabled: history?.CanUndo == true,
                quiet: true, action: "Undo", hint: "Undo  ·  Ctrl+Z")) history!.Undo();
            if (Button(new(x + 36, 11, 34, 33), "", Icon.Redo, enabled: history?.CanRedo == true,
                quiet: true, action: "Redo", hint: "Redo  ·  Ctrl+Y")) history!.Redo();
            Line(x + 80, 15, x + 80, 40, Edge);
        }
        if (width >= 580)
        {
            if (Button(new(x + 90, 11, 36, 33), "", Icon.New, enabled: !Playing,
                action: "New", hint: "New scene or C# project  ·  Ctrl+N")) NewScene();
            if (Button(new(x + 130, 11, 36, 33), "", Icon.Open, enabled: !Playing,
                action: "Open", hint: "Open scene or project  ·  Ctrl+O")) AskOpen();
        }
        if (width < 420) return;
        if (Button(new(x + 170, 11, 72, 33), "Save", Icon.Save, true, !Playing, hint: "Save  ·  Ctrl+S")) Save();
        if (Button(new(x + 245, 11, 29, 33), "", Icon.Arrow, true, !Playing && !EditingCode,
            action: "Save as", hint: "Save as  ·  Ctrl+Shift+S")) Save(true);
    }
}
