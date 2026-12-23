using Duxel.Core;
using Duxel.Game.Content;

namespace Duxel.GameStudio;

public sealed partial class StudioScreen
{
    private sealed class PromptState(string title)
    {
        public string Title => title;
        public string Hint = "";
        public string Value = "";
        public string? Error;
        public string[] Options = [];
        public Action<int>? Select;
        public Action<string>? Submit;
        public int Offset;
        public int Index;
        public bool Fresh = true;
    }
    private PromptState? _dialog, _renderedDialog;
    // Opening, closing and errors need one more frame. It stays set until a presentation pass requests it,
    // because an earlier input pass can handle the event.
    private bool _dialogFrame;

    private void TrackDialog()
    {
        if (ReferenceEquals(_dialog, _renderedDialog)) return;
        _renderedDialog = _dialog;
        _dialogFrame = true;
    }

    private void Prompt(string title, string hint, string current, Action<string> submit) =>
        _dialog = new(title) { Hint = hint, Value = current, Submit = submit };

    private void Choose(string title, string[] labels, Action<int> select) =>
        _dialog = new(title) { Options = labels, Select = select };

    private void Rename() => Prompt("Rename object", "Unique name in this scene", Editor.Selected!.Name,
        name => Editor.Replace(Editor.Selected! with { Name = name }));

    private void EditTitle() => Prompt("Scene name", "Title shown in the game and editor", Editor.Document.Name, Editor.Rename);

    private void Save(bool asCopy = false, Action? afterSave = null)
    {
        if (EditingCode) { if (SaveScript()) afterSave?.Invoke(); return; }
        if (Editor.FilePath == null || asCopy)
        {
            var stem = string.Concat(Editor.Document.Name.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '-' : ch));
            var path = Path.Combine(Folder, stem + ".yaml");
            for (int i = 2; File.Exists(path); i++) path = Path.Combine(Folder, $"{stem}-{i}.yaml");
            Prompt("Save scene", "New YAML path. Keep asset paths relative to the scene.", path, value =>
            {
                var full = Path.GetFullPath(value, Folder);
                if (!full.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase) && !full.EndsWith(".yml", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Use a .yaml or .yml file name.");
                foreach (var node in Editor.Document.Entities)
                {
                    var folder = Path.GetDirectoryName(full)!;
                    foreach (var asset in new[] { node.Texture, node.Sound, node.Model })
                        if (asset != null && !File.Exists(Path.Combine(folder, asset)))
                            throw new IOException("Missing asset in the destination folder: " + asset);
                }
                Editor.Save(full);
                Report("Saved " + full);
                afterSave?.Invoke();
            });
            return;
        }
        try
        {
            using var projectLock = ActiveProject?.LockForSave();
            Editor.Save();
            Report("Saved " + Editor.FilePath);
            afterSave?.Invoke();
        }
        catch (Exception e) when (Recoverable(e)) { Report(e.Message, true); }
    }

    private void AskOpen() => DiscardOr(() => Prompt(Projects == null ? "Open scene" : "Open scene or project",
        Projects == null ? "Path to a Duxel scene (.yaml)" : "Enter a project folder or a scene file (.yaml)",
        Editor.FilePath ?? Folder + Path.DirectorySeparatorChar, name => OpenPath(Path.GetFullPath(name, Folder), null)));

    private void OpenPath(string path, string? starter)
    {
        if (ActiveProject?.Busy == true) throw new IOException("Wait for the current build to finish.");
        var project = Projects?.Open(path, starter);
        SceneEditor editor;
        try
        {
            editor = SceneEditor.Open(project?.ScenePath ?? path);
            if (project == null) { using var check = StudioGame.Create(editor.Document); }
        }
        catch
        {
            project?.Dispose();
            throw;
        }
        _project?.Dispose();
        _project = project;
        _showLayout = false;
        Open(editor);
    }

    private void NewScene() => DiscardOr(() =>
    {
        var scenes = StudioScenes.Templates;
        var starters = Projects?.Starters ?? [];
        var labels = scenes.Select(key => StudioScenes.New(key).Name).Concat(starters.Select(s => s.Title)).ToArray();
        Choose(starters.Count == 0 ? "New scene" : "New scene or project", labels, index =>
        {
            if (index < scenes.Length) { Open(new(StudioScenes.New(scenes[index]))); return; }
            var starter = starters[index - scenes.Length];
            string parent = ActiveProject == null ? _workspace : Path.GetDirectoryName(Folder)!;
            string path = Path.Combine(parent, "MyGame");
            for (int i = 2; Directory.Exists(path) || File.Exists(path); i++) path = Path.Combine(parent, $"MyGame{i}");
            Prompt(starter.Title, "New project folder. Start the name with a letter. Use A-Z, 0-9, _ or -.", path,
                name => OpenPath(Path.GetFullPath(name, parent), starter.Id));
        });
    });

    private void DiscardOr(Action next, bool closing = false)
    {
        if (EditingCode) { LeaveScript(next); return; }
        if (!Editor.Modified) { next(); return; }
        Choose("Unsaved changes", ["Keep editing", closing ? "Save and close" : "Save and continue",
            closing ? "Discard and close" : "Discard and continue"], index =>
        {
            if (index == 1) Save(afterSave: next);
            if (index == 2) next();
        });
    }

    private void Dialog(UiRect screen)
    {
        var state = _dialog!;
        bool fresh = state.Fresh;
        _modal = fresh;
        state.Fresh = false;
        // The first pass moves the keyboard focus and ignores input. Some input is only visible in the frame after it,
        // such as the focus moved by Tab and the text selected by Ctrl+A.
        if (fresh || Key(UiKey.Tab) || _ui.GetKeyModifiers() != KeyModifiers.None ||
            _ui.IsMouseReleased(0) || _ui.GetMouseWheel() != 0) _dialogFrame = true;
        _click = !fresh && _ui.IsMouseClicked(0);
        int count = state.Options.Length;
        int visible = Math.Min(count, Math.Clamp((int)((screen.Height - 125) / 37), 1, 12));
        float w = Math.Clamp(screen.Width - 32, 220, count != 0 ? 360 : 580);
        float h = count != 0 ? 90 + visible * 37 : 210;
        float x = (screen.Width - w) / 2, y = (screen.Height - h) / 2;
        Box(screen, new(3, 6, 14, 184));
        Box(new(x, y, w, h), Panel, 11);
        _draw.AddRect(new(x, y, w, h), Edge, 11);
        Label(new(x + 21, y + 9, w - 80, 38), state.Title, Text, 18);
        bool cancel = Button(new(x + w - 48, y + 12, 30, 30), "", Icon.Cross, quiet: true, action: "Close dialog") ||
            (!fresh && Key(UiKey.Escape));
        bool submit = !fresh && Key(UiKey.Enter);
        if (count > 0)
        {
            state.Offset = Math.Clamp(state.Offset - (int)(_ui.GetMouseWheel() * 3), 0, count - visible);
            bool tab = Key(UiKey.Tab);
            if (!fresh && (tab || Key(UiKey.DownArrow) || Key(UiKey.UpArrow)))
            {
                bool next = tab ? (_ui.GetKeyModifiers() & KeyModifiers.Shift) == 0 : Key(UiKey.DownArrow);
                int index = state.Index + (next ? 1 : -1);
                state.Index = tab ? (index + count) % count : Math.Clamp(index, 0, count - 1);
                state.Offset = Math.Clamp(state.Offset, state.Index - visible + 1, state.Index);
            }
            for (int i = 0; i < visible; i++)
            {
                int n = i + state.Offset;
                if (Button(new(x + 18, y + 55 + 37 * i, w - 36, 32), state.Options[n], selected: n == state.Index,
                    action: $"Option {n}", hint: state.Options[n]))
                { submit = true; state.Index = n; }
            }
            if (count != visible)
                Label(new(x + 16, y + h - 31, w - 32, 26), $"{state.Offset + 1}–{state.Offset + visible} / {count}     Scroll for more", Muted, 12);
        }
        else
        {
            Label(new(x + 22, y + 48, w - 44, 29), state.Hint, Muted, 13);
            _ui.SetCursorScreenPos(new(x + 22, y + 83));
            _ui.SetNextItemWidth(w - 44);
            _ui.InputText("##StudioValue", ref state.Value, 2048, UiInputTextFlags.AutoSelectAll);
            if (fresh) _ui.SetKeyboardFocusHere();
            cancel |= Button(new(x + w - 207, y + h - 50, 85, 31), "Cancel");
            submit |= Button(new(x + w - 112, y + h - 50, 91, 31), "Apply", Icon.Check, primary: true);
        }
        if (state.Error != null)
            Label(new(x + 21, y + h - (count > 0 ? 33 : 88), w - 42, 29), state.Error, Coral, 12);
        if (cancel) { _dialog = null; return; }
        if (!submit) return;
        _dialog = null;
        try
        {
            if (state.Select != null) state.Select(state.Index);
            else state.Submit!(state.Value.Trim());
        }
        catch (Exception e) when (Recoverable(e))
        {
            state.Error = e.Message;
            _dialog = state;
            _dialogFrame = true; // The error label was skipped above.
            Report(e.Message, true);
        }
    }
}
