using System.Globalization;
using System.Numerics;
using Duxel.Core;
using Duxel.Game.Content;

namespace Duxel.GameStudio;

public sealed partial class StudioScreen
{
    private string? _field;
    private float _fieldX, _fieldStart;
    private int _panelScroll;
    private static readonly string[] TintNames = ["White", "Amber", "Coral", "Violet", "Blue", "Mint"];
    private static readonly UiColor[] Swatches =
        [new(255,255,255), new(250,203,116), new(255,146,137), new(188,154,255), new(128,201,255), new(129,240,194)];

    private void Inspector(UiRect r)
    {
        float x = r.X + 16, y = r.Y, w = r.Width - 32;
        Box(r with { X = r.X + 1, Width = r.Width - 1 }, Panel);
        if (ExpandedProfile)
        {
            Diagnostics(r);
            return;
        }
        ShowEffects = PanelTabs(x - 2, y, "Inspector", "Effects", ShowEffects);
        var node = Editor.Selected;
        if (w >= 234)
            Label(new(x + 158, y, w - 158, 42), ShowEffects ? Editor.Document.Template : node?.Kind ?? "",
                Blue, 13, UiItemHorizontalAlign.Right);
        y += 42;
        float metrics = Math.Clamp(MathF.Floor(r.Height * .265f), 162, 211);
        var body = new UiRect(r.X, y, r.Width, r.Height - 42 - metrics);
        _ui.PushClipRect(body, true);
        if (ShowEffects) EffectsPanel(body);
        else if (node == null)
        {
            Label(new(x, y, w, 40), "Select an object to edit it.", Muted, 13);
        }
        else
        {
            float content = 504 + (node.Collider != null ? 38 : 0);
            if (Over(body)) _panelScroll -= (int)(_ui.GetMouseWheel() * 38);
            _panelScroll = Math.Clamp(_panelScroll, 0, (int)Math.Max(0, content - body.Height));
            y -= _panelScroll;
            // Clip input along with the drawing commands for scrolled-out fields.
            bool locked = _modal;
            _modal |= Playing;
            var name = new UiRect(x, y, w - 37, 33);
            var rename = Interact(name, "Rename object", hint: "Rename object  ·  F2", cursor: UiMouseCursor.TextInput);
            FrameControl(name, rename, field: true);
            Label(new(x + 10, y, w - 54, 33), node.Name, Text, 14);
            if (rename.Activated) Rename();
            if (Button(new(x + w - 33, y, 33, 33), "", node.Visible ? Icon.Eye : Icon.Hidden,
                action: "Toggle visibility", hint: node.Visible ? "Hide object" : "Show object"))
                Editor.Replace(node with { Visible = !node.Visible });
            y += 46;
            Line(x, y, x + w, y, Edge);
            Label(new(x, y, w, 34), "Transform", Text, 14);

            var pose = node.Sample(_time);
            y += 35;
            bool spatial = Editor.Document.Template == "Windpost";
            var pos = Triplet("Position", pose.Position, x, y, w, spatial ? .02f : 1, -100000, 100000); y += 36;
            var rot = Triplet("Rotation", pose.Rotation, x, y, w, .5f, -36000, 36000); y += 36;
            var scale = Triplet("Scale", pose.Scale, x, y, w, .01f, .01f, 100); y += 36;
            if (pos != pose.Position || rot != pose.Rotation || scale != pose.Scale)
                ChangePose(new(pos, rot, scale));
            if (Choice("Parent", node.Parent ?? "Scene root", x, y, w))
            {
                var items = Editor.Document.Entities;
                var names = items.Take(Editor.Selection).Select(obj => obj.Name).Prepend("Scene root").ToArray();
                Choose("Parent", names, i => Editor.Replace(node with { Parent = i == 0 ? null : names[i] }));
            }
            y += 43;
            Line(x, y, x + w, y, Edge);
            Label(new(x, y, w, 34), "Components", Text, 14);
            y += 35;
            if (ActiveProject is { } project)
            {
                if (Choice("Behavior", node.Behavior ?? "None", x, y, w))
                {
                    var choices = project.Scripts.Where(s => !s.Contains('/') && s != "Game.cs")
                        .Select(s => s[..^3]).Prepend("None").ToArray();
                    Choose("C# behavior", choices, index => Editor.Replace(node with { Behavior = index == 0 ? null : choices[index] }));
                }
            }
            else if (spatial)
                Label(new(x, y, w, 29), "Role         " + (node.Kind switch
                {
                    "Courier" => "Pilot", "Ring" => "Delivery gate", _ => "Scenery"
                }), Text, 13);
            else if (Editor.Document.Template == "City")
                Label(new(x, y, w, 29), "Zoning     " + (CityGame.IsBuilding(node.Kind) ? node.Kind : "Decoration"), Text, 13);
            else if (Editor.Document.Template == "Marble")
                Label(new(x, y, w, 29), "Rule       " + (node.Kind switch
                {
                    "Orb" => "Dynamic marble", "Void" => "Fall sensor", "Nova" => "Collectible",
                    "Gate" => "Finish sensor", _ => node.Collider != null ? "Static obstacle" : "Decoration"
                }), Text, 13);
            else if (Choice("Behavior", node.Behavior ?? "None", x, y, w))
            {
                string[] names = ["None", "Walk", "Spin"];
                Choose("C# behavior", names, i => Editor.Replace(node with { Behavior = i == 0 ? null : names[i] }));
            }
            y += 36;
            if (spatial)
            {
                if (Choice("Model", node.Model ?? (node.Kind == "Courier" ? "Aster.gltf" : "Built-in / " + node.Kind), x, y, w))
                    ModelAsset(false);
            }
            else if (Choice("Texture", node.Texture ?? (ActiveProject != null ? "None" : "Built-in / " + node.Kind), x, y, w)) ImageAsset(false);
            y += 36;
            if (Choice("Sound", node.Sound ?? "Default", x, y, w))
                Prompt("Sound effect", "WAV file relative to " + Folder, node.Sound ?? "", value =>
                {
                    var next = node with { Sound = value.Length == 0 ? null : value.Replace('\\', '/') };
                    new SceneDocument("Preview", [next with { Parent = null }]) { Duration = Editor.Document.Duration }.Validate();
                    if (next.Sound != null) Duxel.Game.SoundClip.LoadWave(Path.GetFullPath(next.Sound, Folder));
                    Editor.Replace(next);
                });
            y += 36;
            bool circle = Editor.Document.Template == "Marble" && MarbleGame.RoundCollider(node.Kind);
            if (spatial)
            {
                if (node.Kind == "Box" && node.Model == null)
                {
                    if (Choice("Texture", node.Texture ?? "Solid", x, y, w)) ImageAsset(false);
                }
                else Label(new(x, y, w, 29), "Shader     " + (node.Model == null ? "Sunlight" : "glTF materials"), Muted, 13);
            }
            else if (Choice("Collider", node.Collider == null ? "None" : circle ? "Circle" : "Box", x, y, w))
                Editor.Replace(node with { Collider = node.Collider == null ? node.Size * .7f : null });
            y += 36;
            if (node.Collider is { } bounds)
            {
                var next = Pair("Hit size", bounds, x, y, w, .5f, .05f, 10000);
                if (next != bounds) Editor.Replace(node with { Collider = next });
                y += 38;
            }
            var size = Pair(spatial ? "Pick size" : "Size", node.Size, x, y, w, .5f, .1f, 10000);
            if (size != node.Size) Editor.Replace(node with { Size = size });
            y += 38;
            Label(new(x, y, 57, 29), "Tint", Muted, 13);
            float step = (w - 64) / Swatches.Length;
            for (int i = 0; i < Swatches.Length; i++)
            {
                float cx = x + 64 + step * (i + .5f);
                var slot = new UiRect(cx - step / 2, y, step, 29);
                var tint = Interact(slot, TintNames[i]);
                FocusRing(slot, tint);
                if (tint.Hovered || node.Tint == Swatches[i]) _draw.AddCircle(new(cx, y + 14), 10, Blue, 24, 1.5f);
                Dot(cx, y + 14, 7, Swatches[i]);
                if (tint.Activated) Editor.Replace(node with { Tint = Swatches[i] });
            }
            if (content > body.Height)
            {
                float h = body.Height * body.Height / content;
                Box(new(r.X + r.Width - 6, body.Y + _panelScroll * body.Height / content, 3, h), Edge, 1);
            }
            _modal = locked;
            if (_field != null && !_down) EndDrag();
        }
        _ui.PopClipRect();
        Diagnostics(new(r.X, r.Y + r.Height - metrics, r.Width, metrics));
    }

    private bool Choice(string name, string value, float x, float y, float w)
    {
        Label(new(x, y, 62, 29), name, Muted, 13);
        var r = new UiRect(x + 65, y, w - 65, 29);
        var choice = Interact(r, name);
        FrameControl(r, choice);
        Label(new(r.X + 10, y, r.Width - 32, 29), value, Text, 13);
        Glyph(Icon.Arrow, r.X + r.Width - 15, y + 14.5f, Muted);
        return choice.Activated;
    }

    private Vector2 Pair(string name, Vector2 value, float x, float y, float w, float speed, float lo, float hi)
    {
        var v = Triplet(name, new(value, 0), x, y, w, speed, lo, hi, 2);
        return new(v.X, v.Y);
    }

    private Vector3 Triplet(string name, Vector3 value, float x, float y, float w, float speed, float lo, float hi, int axes = 3)
    {
        Label(new(x, y, 64, 29), name, Muted, 13);
        float part = (w - 61) / axes;
        for (int i = 0; i < axes; ++i)
        {
            var rect = new UiRect(x + 65 + i * part, y, part - 4, 29);
            string axis = i switch { 0 => "X", 1 => "Y", _ => "Z" };
            string key = name + axis;
            var hot = Hot(rect, UiMouseCursor.ResizeEW);
            FrameControl(rect, new(false, hot, _field == key), field: true);
            Label(new(rect.X + 5, y, 11, 29), axis, i == 0 ? Coral : i == 1 ? Mint : Blue, 11);
            Label(new(rect.X + 16, y, rect.Width - 20, 29), value[i].ToString("0.##", CultureInfo.InvariantCulture),
                Text, 12, UiItemHorizontalAlign.Center);
            if (hot && _click)
            {
                if (_ui.IsMouseDoubleClicked(0))
                {
                    int index = i;
                    Prompt(name + "  /  " + axis, $"Enter a value from {lo} to {hi}.",
                        value[index].ToString("R", CultureInfo.InvariantCulture), text =>
                        {
                            if (!float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float v)
                                || !float.IsFinite(v) || v < lo || v > hi) throw new FormatException("Value out of range.");
                            var current = Editor.Selected!;
                            var pose = current.Sample(_time);
                            var result = value;
                            result[index] = v;
                            switch (name)
                            {
                                case "Position": ChangePose(pose with { Position = result }); break;
                                case "Rotation": ChangePose(pose with { Rotation = result }); break;
                                case "Scale": ChangePose(pose with { Scale = result }); break;
                                case "Pick size":
                                case "Size": Editor.Replace(current with { Size = new(result.X, result.Y) }); break;
                                case "Hit size": Editor.Replace(current with { Collider = new(result.X, result.Y) }); break;
                            }
                        });
                }
                else
                {
                    Editor.BeginGesture();
                    _animate = false;
                    _field = key;
                    _fieldX = _mouse.X;
                    _fieldStart = value[i];
                }
            }
            if (_field == key && _down)
                value[i] = Math.Clamp(_fieldStart + (_mouse.X - _fieldX) * speed, lo, hi);
        }
        return value;
    }
}
