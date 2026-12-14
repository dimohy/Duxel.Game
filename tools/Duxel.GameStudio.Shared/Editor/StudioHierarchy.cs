using System.Numerics;
using Duxel.Core;
using Duxel.Game.Content;

namespace Duxel.GameStudio;

public sealed partial class StudioScreen
{
    private string _filter = "";
    private int _listStart, _rows = 1;
    private readonly List<int> _matches = [];
    private SceneDocument? _listed;
    private string _listedFilter = "";
    private (int Parent, int Depth, bool Branch)[] _tree = [];
    private readonly HashSet<string> _collapsed = new(StringComparer.Ordinal);
    private static readonly string[] GroveProps = ["Scout", "Pine", "Maple", "Stone", "Cabin", "Beacon", "Flower", "Crate"];
    private static readonly string[] OrbitProps = ["Orb", "Nova", "Gate", "Void", "Rail", "Pin", "Bumper", "Moon"];
    private string[] Palette => Editor.Document.Template switch
    {
        "Marble" => OrbitProps,
        "City" => CityGame.Palette,
        "Windpost" => WindpostGame.Palette,
        _ => GroveProps
    };

    private void Filter() => Prompt("Filter hierarchy", "Name or object type", _filter, text =>
    {
        _filter = text;
        _listStart = 0;
    });

    // A child can appear anywhere after its parent in the document. Build the
    // visual order without rearranging the draw order or the game's entity indices.
    private void BuildRows()
    {
        if (ReferenceEquals(Editor.Document, _listed) && _filter == _listedFilter) return;
        _listed = Editor.Document;
        _listedFilter = _filter;
        _matches.Clear();
        var items = Editor.Document.Entities;
        _tree = new (int, int, bool)[items.Length];
        var indices = new Dictionary<string, int>(items.Length, StringComparer.Ordinal);
        var children = new List<int>?[items.Length + 1];
        for (int i = 0; i < items.Length; i++)
        {
            var node = items[i];
            int parent = node.Parent == null ? -1 : indices[node.Parent];
            indices.Add(node.Name, i);
            (children[parent + 1] ??= []).Add(i);
            _tree[i] = (parent, parent == -1 ? 0 : _tree[parent].Depth + 1, false);
            if (parent != -1) _tree[parent].Branch = true;
        }
        var pending = new Stack<int>();
        pending.Push(-1);
        while (pending.TryPop(out int index))
        {
            if (index >= 0)
            {
                var node = items[index];
                if (_filter == "" || node.Name.Contains(_filter, StringComparison.OrdinalIgnoreCase)
                    || node.Kind.Contains(_filter, StringComparison.OrdinalIgnoreCase)) _matches.Add(index);
                if (_filter == "" && _collapsed.Contains(node.Name)) continue;
            }
            if (children[index + 1] is { } list)
                for (int i = list.Count - 1; i >= 0; --i) pending.Push(list[i]);
        }
    }

    private void Reveal()
    {
        if (Editor.Selection < 0) return;
        BuildRows();
        for (int index = _tree[Editor.Selection].Parent; index >= 0; index = _tree[index].Parent)
            if (_collapsed.Remove(Editor.Document.Entities[index].Name)) _listed = null;
        if (_filter != "" && !_matches.Contains(Editor.Selection)) _filter = "";
        BuildRows();
        int visible = _matches.IndexOf(Editor.Selection);
        if (visible < _listStart) _listStart = visible;
        if (visible >= _listStart + _rows) _listStart = visible - _rows + 1;
    }

    private void Thumbnail(string kind, UiRect slot, bool visible = true)
    {
        if (!_ui.IsPresentationPass) return;
        if (Editor.Document.Template == "Windpost")
        {
            Thumbnail3D(kind, slot);
            if (!visible) Box(slot, new(20, 25, 40, 154));
            return;
        }
        if (Editor.Document.Template == "City" && CityGame.IsBuilding(kind))
        {
            _canvas!.Town.Thumbnail(_draw, Enum.Parse<Building>(kind), slot);
            if (!visible) Box(slot, new(20, 25, 40, 154));
            return;
        }
        if (Editor.Document.Template == "Marble" && kind != "Sprite")
        {
            var camera = new UiCamera2D(slot, default, Math.Min(slot.Width, slot.Height) / 52);
            var art = new OrbitArt(_canvas!, camera, 0);
            art.DrawNode(kind, default, kind == "Rail" ? new(46, 10) : new(32), -.25f, StudioCanvas.White, false, false);
            if (!visible) Box(slot, new(20, 25, 40, 154));
            return;
        }
        var frame = _canvas!.Art.Get(kind);
        float s = Math.Min(slot.Width, slot.Height), x = slot.X + (slot.Width - s) * .5f;
        float y = slot.Y + (slot.Height - s) * .5f;
        _draw.AddImage(frame.Texture, new(x, y), new(x + s, y + s), frame.Min, frame.Max,
            visible ? StudioCanvas.White : new(174, 199, 222, 96));
    }

    private void Hierarchy(UiRect r)
    {
        Box(r with { Width = r.Width - 1 }, Panel);
        float x = r.X, y = r.Y, w = r.Width;
        Label(new(x + 15, y, w - 124, 42), "Hierarchy", Text, 15);
        if (Button(new(x + w - 106, y + 7, 31, 28), "", Icon.Search, _filter != "", quiet: true,
            action: "Find object", hint: "Find object  ·  Ctrl+F")) Filter();
        if (Button(new(x + w - 73, y + 7, 31, 28), "", Icon.Copy, enabled: !Playing && !EditingCode && Editor.Selected != null,
            quiet: true, action: "Duplicate", hint: "Duplicate object  ·  Ctrl+D"))
            Duplicate();
        if (Button(new(x + w - 40, y + 7, 31, 28), "", Icon.Minus, enabled: !Playing && !EditingCode && Editor.Selected != null,
            quiet: true, action: "Delete", hint: "Delete object  ·  Del"))
            Editor.Delete();

        y += 42;
        float tray = Math.Clamp(MathF.Round(r.Height * .29f), 187, 239);
        float limit = r.Y + r.Height - tray;
        if (_filter != "")
        {
            if (Button(new(x + 10, y, w - 20, 28), _filter, Icon.Cross, true, action: "Clear filter")) { _filter = ""; _listStart = 0; }
            y += 32;
        }
        var region = new UiRect(x, y, w - 1, limit - y);
        const float row = 29;
        _rows = Math.Max(1, (int)(region.Height / row));
        var items = Editor.Document.Entities;
        BuildRows();
        if (Over(region)) _listStart -= (int)MathF.Round(_ui.GetMouseWheel() * 3);
        int max = Math.Max(0, _matches.Count - _rows);
        _listStart = Math.Clamp(_listStart, 0, max);
        _draw.PushClipRect(region);
        if (_matches.Count == 0) Label(new(x + 15, y, w - 30, 40), "No objects", Muted, 13);
        for (int n = _listStart; n < _matches.Count && n < _listStart + _rows; n++, y += row)
        {
            int i = _matches[n];
            var item = items[i];
            var rect = new UiRect(x + 7, y, w - 17, row - 2);
            bool active = Editor.Selection == i;
            bool hot = Hot(rect);
            if (active || hot) Box(rect, active ? Active : Hover, 4);
            if (active) Box(new(rect.X, rect.Y + 4, 3, rect.Height - 8), Blue, 1);
            bool branch = _tree[i].Branch && _filter == "";
            float offset = _filter != "" ? 0 : Math.Min(_tree[i].Depth * 14, w - 154);
            if (offset > 0)
            {
                float stem = x + 18 + offset - 14;
                Line(stem, y, stem, y + 14, Edge);
                Line(stem, y + 14, stem + (branch ? 6 : 14), y + 14, Edge);
            }
            if (branch) Glyph(_collapsed.Contains(item.Name) ? Icon.Next : Icon.Arrow, x + 18 + offset, y + 14, Muted);
            if (ActiveProject != null)
                Glyph(item.Behavior != null ? Icon.Play : Icon.Focus, x + 36 + offset, y + 14, item.Behavior != null ? Mint : Blue);
            else Thumbnail(item.Kind, new(x + 23 + offset, y, 26, 26), item.Visible);
            Label(new(x + 55 + offset, y, w - 100 - offset, 27), item.Name, !item.Visible ? Dim : active ? Text : Muted, 13);
            if (hot || active || !item.Visible)
                Glyph(item.Visible ? Icon.Eye : Icon.Hidden, x + w - 30, y + 14, item.Visible ? Muted : Dim);
            else if (!item.Keys.IsEmpty) Glyph(Icon.Key, x + w - 30, y + 14, Gold);
            if (!hot || !_click) continue;
            if (branch && _mouse.X < x + 27 + offset)
            {
                if (!_collapsed.Remove(item.Name)) _collapsed.Add(item.Name);
                _listed = null;
            }
            else
            {
                Editor.Select(i);
                if (_mouse.X > x + w - 45 && !Playing && !EditingCode) Editor.Replace(item with { Visible = !item.Visible });
                else if (_ui.IsMouseDoubleClicked(0)) FrameSelection();
            }
        }
        if (max > 0)
        {
            float h = region.Height * _rows / _matches.Count;
            Box(new(x + w - 6, region.Y + (region.Height - h) * _listStart / max, 3, h), Edge, 1);
            if (Hot(new(x + w - 10, region.Y, 10, region.Height), UiMouseCursor.ResizeNS) && _down)
                _listStart = (int)Math.Clamp((_mouse.Y - region.Y - h / 2) * max / (region.Height - h), 0, max);
        }
        _draw.PopClipRect();

        y = limit;
        Line(x, y, x + w, y, Edge);
        if (ActiveProject is { } project)
        {
            ProjectFilesPanel(new(x, y, w, tray), project);
            return;
        }
        Label(new(x + 15, y, w - 103, 41), "Assets", Text, 15);
        bool spatial = Editor.Document.Template == "Windpost";
        if (Button(new(x + w - 97, y + 6, 84, 29), spatial ? "Model" : "Image", Icon.Plus, enabled: !Playing, action: "Import asset"))
        {
            if (spatial) ModelAsset(true); else ImageAsset(true);
        }
        y += 42;
        float cell = (w - 25) / 4;
        float height = (tray - 50) * .5f;
        var palette = Palette;
        _ui.PushID("Assets");
        for (int i = 0; i < palette.Length; i++)
        {
            var tile = new UiRect(x + 11 + i % 4 * cell, y + i / 4 * height, cell - 4, height - 5);
            var add = Interact(tile, palette[i], !Playing);
            Box(tile, add.Held ? Checked : add.Hovered ? Hover : Field, 5);
            FocusRing(tile, add);
            Thumbnail(palette[i], new(tile.X, tile.Y + 1, tile.Width, tile.Height - 19));
            Label(new(tile.X, tile.Y + tile.Height - 21, tile.Width, 18), palette[i], add.Hovered ? Text : Muted, 11, UiItemHorizontalAlign.Center);
            if (add.Activated) AddProp(palette[i]);
        }
        _ui.PopID();
    }

    private void Duplicate()
    {
        if (Game is WindpostGame) Editor.Duplicate(new(1, 0, -1));
        else Editor.Duplicate();
        Reveal();
    }

    private void AddProp(string kind, string? texture = null, string? model = null)
    {
        var c = _center ?? new UiVector2(Game?.Center.X ?? 480, Game?.Center.Y ?? 320);
        var node = Editor.Document.Template == "Windpost"
            ? StudioScenes.Aerial(Editor.UniqueName(kind), kind, _focus) with { Model = model }
            : StudioScenes.Prop(Editor.UniqueName(kind), kind, new Vector2(c.X, c.Y)) with { Texture = texture };
        Editor.Add(node);
        _filter = "";
        Reveal();
        Report("Added " + node.Name);
    }

    private void ImageAsset(bool create)
    {
        Prompt("Image asset", "Image path relative to " + Folder, create ? "" : Editor.Selected!.Texture ?? "", value =>
        {
            string? path = value.Length == 0 ? null : value.Replace('\\', '/');
            if (create && path == null) throw new InvalidDataException("Choose an image first.");
            var node = (create ? StudioScenes.Prop("Sprite", "Sprite", default) : Editor.Selected!) with { Texture = path };
            new SceneDocument("Preview", [node with { Parent = null }]) { Duration = Editor.Document.Duration }.Validate();
            if (path != null)
            {
                var file = Path.GetFullPath(path, Folder);
                if (_ui.IsPresentationPass) _canvas!.Images.Load(file);
                else UiImageTexture.LoadFromFile(file, new(1));
            }
            if (create) AddProp("Sprite", path); else Editor.Replace(node);
        });
    }
}
