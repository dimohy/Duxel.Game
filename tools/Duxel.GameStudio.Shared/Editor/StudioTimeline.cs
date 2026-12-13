using System.Numerics;
using Duxel.Game.Content;
using Duxel.Core;

namespace Duxel.GameStudio;

public sealed partial class StudioScreen
{
    private static int KeyIndex(SceneNode node, float seconds)
    {
        for (int i = 0; i < node.Keys.Length; i++)
            if (Math.Abs(node.Keys[i].Time - seconds) < .0001f) return i;
        return -1;
    }

    private void ChangePose(Pose pose)
    {
        if (Editor.Selected is not { } node) return;
        _animate = false;
        try
        {
            if (node.Keys.IsEmpty) Editor.Replace(node with { Transform = pose });
            else Editor.Replace(node.SetKey(_time, pose));
        }
        catch (InvalidDataException e) when (Editor.InGesture)
        {
            EndDrag(cancel: true);
            Report(e.Message, true);
        }
    }

    private void ToggleKey()
    {
        if (Editor.Selected is not { } node) return;
        _animate = false;
        int key = KeyIndex(node, _time);
        if (key >= 0)
        {
            var pose = node.Sample(_time);
            Editor.Replace(node with { Keys = node.Keys.RemoveAt(key), Transform = node.Keys.Length == 1 ? pose : node.Transform });
        }
        else Editor.Replace(node.SetKey(_time, node.Sample(_time)));
    }

    private void NextKey(int direction)
    {
        if (Editor.Selected is not { } node || node.Keys.Length == 0) return;
        _animate = false;
        if (direction > 0)
        {
            foreach (var key in node.Keys) if (key.Time > _time) { _time = key.Time; return; }
            _time = node.Keys[0].Time;
        }
        else
        {
            for (int i = node.Keys.Length - 1; i >= 0; --i)
                if (node.Keys[i].Time < _time) { _time = node.Keys[i].Time; return; }
            _time = node.Keys[^1].Time;
        }
    }

    private void Timeline(UiRect r)
    {
        float x = r.X + 15, y = r.Y + 9, w = r.Width - 30;
        Box(r, Panel);
        Line(r.X, r.Y, r.X + r.Width, r.Y, Edge);
        var node = Editor.Selected;
        bool hasTrack = node != null && !node.Keys.IsEmpty;
        bool atKey = hasTrack && KeyIndex(node!, _time) != -1;
        float duration = Editor.Document.Duration;
        if (Button(new(x, y, 30, 27), "", _animate ? Icon.Pause : Icon.Play, _animate, !Playing, Mint,
            action: "Preview animation", hint: _animate ? "Pause animation" : "Preview animation"))
            _animate = !_animate;
        if (Button(new(x + 34, y, 28, 27), "", Icon.Back, enabled: hasTrack && !Playing, action: "Previous key")) NextKey(-1);
        if (Button(new(x + 66, y, 28, 27), "", Icon.Next, enabled: hasTrack && !Playing, action: "Next key")) NextKey(1);
        if (Button(new(x + 100, y, 102, 27), atKey ? "Remove" : "Add key", Icon.Key, atKey, node != null && !Playing, Gold,
            action: "Toggle key", hint: atKey ? "Remove key  ·  K" : "Add key  ·  K"))
            ToggleKey();
        if (_animate && !Playing)
        {
            _time = (float)((_time + _elapsed) % duration);
            _preview?.Scrub(_time);
        }
        float time = Playing ? (float)(Game!.Seconds % duration) : _time;
        if (w > 446) Label(new(x + 217, y, w - 377, 27), node?.Name ?? "Timeline", Muted, 13);
        if (Button(new(x + w - 147, y, 147, 27), $"{time:F2} s   /   {duration:0.##} s", enabled: !Playing, quiet: true, action: "Edit duration"))
            Prompt("Duration", "Loop length in seconds", FormattableString.Invariant($"{duration:R}"), text =>
            {
                float value = float.Parse(text, System.Globalization.CultureInfo.InvariantCulture);
                if (value < .01f || value > 3600) throw new FormatException("Choose a duration between 0.01 and 3600.");
                Editor.SetDuration(value);
                _time = Math.Min(value, _time);
            });
        var lane = new UiRect(x + 8, y + 35, w - 16, r.Height - 53);
        float trackY = lane.Y + lane.Height * .68f;
        Box(new(x, trackY - 12, w, 24), Field, 4);
        int marks = Math.Clamp((int)(w / 73), 3, 12);
        for (int i = 0; i <= marks; i++)
        {
            float cx = lane.X + lane.Width * i / marks;
            Line(cx, lane.Y + 18, cx, trackY + 11, Edge);
            Label(new(cx - (i == marks ? 40 : 0), lane.Y, 46, 18), $"{duration * i / marks:0.##}",
                Muted, 11, i == marks ? UiItemHorizontalAlign.Right : UiItemHorizontalAlign.Left);
        }
        if (node != null)
            foreach (var key in node.Keys)
                Glyph(Icon.Key, lane.X + lane.Width * key.Time / duration, trackY, Gold);
        if (!Playing && Hot(lane, UiMouseCursor.ResizeEW) && _click) { _scrub = true; _animate = false; }
        if (!_down) _scrub = false;
        if (_scrub)
        {
            _time = Math.Clamp(MathF.Round((_mouse.X - lane.X) / lane.Width * duration * 60) / 60, 0, duration);
            if (node != null)
                foreach (var key in node.Keys)
                    if (MathF.Abs(_mouse.X - lane.X - lane.Width * key.Time / duration) < 6) { _time = key.Time; break; }
            time = _time;
            _preview?.Scrub(_time);
        }
        float at = lane.X + lane.Width * time / duration;
        Line(at, lane.Y + 14, at, trackY + 16, Mint, 1.5f);
        _draw.AddTriangleFilled(new(at - 5, lane.Y + 14), new(at + 5, lane.Y + 14), new(at, lane.Y + 22), Mint);
    }
}
