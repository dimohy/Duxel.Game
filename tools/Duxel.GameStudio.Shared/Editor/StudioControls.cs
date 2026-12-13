using Duxel.Core;

namespace Duxel.GameStudio;

public sealed partial class StudioScreen
{
    private static readonly UiColor Control = new(36, 45, 61), Outline = new(55, 68, 89),
        Checked = new(43, 70, 111), CheckedEdge = new(77, 118, 178), Focus = new(170, 211, 255);
    private string? _pointerHint, _focusHint;

    // The editor owns the drawing. Duxel owns pointer capture, keyboard focus and activation.
    private UiButtonInteraction Interact(UiRect bounds, string id, bool enabled = true, string? hint = null,
        UiMouseCursor cursor = UiMouseCursor.Hand)
    {
        if (_modal) return default;
        if (!enabled) _ui.PushItemFlag(UiItemFlags.Disabled, true);
        UiButtonInteraction state;
        try
        {
            state = _ui.ButtonAt(id, bounds, hint ?? id, keyboardNavigation: !Playing && _dialog == null);
        }
        finally
        {
            if (!enabled) _ui.PopItemFlag();
        }
        if (state.Hovered)
        {
            _ui.SetMouseCursor(cursor);
            _pointerHint = hint ?? id;
        }
        if (state.FocusVisible) _focusHint = hint ?? id;
        if (state.Activated) _ui.RequestFrameAt(_ui.GetTime());
        return state;
    }

    private void FrameControl(UiRect r, UiButtonInteraction state, bool selected = false, bool enabled = true,
        bool quiet = false, bool primary = false, bool field = false)
    {
        if (quiet && !selected && !state.Hovered && !state.FocusVisible && !state.Held) return;
        UiColor fill = state switch
        {
            _ when !enabled => Surface,
            { Held: true } when primary => new(66, 192, 156),
            { Hovered: true } when primary => new(132, 242, 210),
            _ when primary => Mint,
            { Held: true } => new(31, 51, 81),
            { Hovered: true } when selected => new(53, 83, 129),
            _ when selected => Checked,
            { Hovered: true } => Hover,
            _ => field ? Field : Control
        };
        Box(r, fill, 5);
        if (enabled && !primary && !state.FocusVisible)
        {
            var edge = state.Held || state.Hovered ? Blue : selected ? CheckedEdge : field ? Edge : Outline;
            _draw.AddRect(r, edge, 5, 1);
        }
        FocusRing(r, state);
    }

    private void FocusRing(UiRect r, UiButtonInteraction state)
    {
        if (state.FocusVisible)
            _draw.AddRect(new(r.X - 1, r.Y - 1, r.Width + 2, r.Height + 2), Focus, 6, 2);
    }

    private bool Button(UiRect r, string title, Icon? icon = null, bool selected = false, bool enabled = true,
        UiColor? accent = null, bool quiet = false, string? action = null, string? hint = null, bool primary = false)
    {
        var state = Interact(r, action ?? title, enabled, hint);
        FrameControl(r, state, selected, enabled, quiet, primary);
        var ink = !enabled ? Dim : primary ? new UiColor(10, 41, 37)
            : accent ?? (selected || state.Hovered || !quiet ? Text : Muted);
        if (icon is { } glyph)
        {
            const float spacing = 7, symbol = 16;
            var caption = title.Length == 0 ? default : CaptionSize(title, 13, r.Width - symbol - spacing - 10, r.Height);
            float group = title.Length == 0 ? symbol : symbol + spacing + caption.Width;
            float left = Math.Max(5, (r.Width - group) * .5f);
            Glyph(glyph, r.X + left + symbol * .5f, r.Y + r.Height * .5f, ink);
            if (title.Length > 0)
            {
                float start = left + symbol + spacing;
                _ui.DrawTextAligned(new(r.X + start, r.Y, r.Width - start - 3, r.Height), title, ink,
                    UiItemHorizontalAlign.Left, UiItemVerticalAlign.InkCenter, caption.Size);
            }
        }
        else Label(new(r.X + 3, r.Y, r.Width - 6, r.Height), title, ink, 13, UiItemHorizontalAlign.Center);
        return state.Activated;
    }

    private bool PanelTabs(float x, float y, string first, string second, bool showSecond)
    {
        var a = new UiRect(x, y + 7, 76, 27);
        var b = new UiRect(x + 78, y + 7, 70, 27);
        var left = Interact(a, first);
        var right = Interact(b, second);
        if (left.Activated) showSecond = false;
        if (right.Activated) showSecond = true;
        float size = Math.Min(CaptionSize(first, 13, a.Width - 12, a.Height).Size,
            CaptionSize(second, 13, b.Width - 12, b.Height).Size);
        Box(new(x - 2, y + 5, 152, 31), Field, 7);
        Tab(a, left, first, !showSecond);
        Tab(b, right, second, showSecond);
        return showSecond;

        void Tab(UiRect r, UiButtonInteraction state, string title, bool selected)
        {
            FrameControl(r, state, selected, quiet: true);
            _ui.DrawTextAligned(r, title, selected || state.Hovered ? Text : Muted,
                UiItemHorizontalAlign.Center, UiItemVerticalAlign.InkCenter, size);
        }
    }
}
