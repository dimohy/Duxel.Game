using Duxel.Core;
using Duxel.Game.Content;

namespace Duxel.GameStudio;

public sealed partial class StudioScreen
{
    private UiCodeEditor? _code;
    private string _script = "", _source = "", _originalSource = "", _sourceRevision = "";
    private int _fileStart;
    public bool EditingCode => _code != null;
    public bool ScriptModified => EditingCode && _source != _originalSource;
    private static string SourceLabel(string file) => file.StartsWith("Film/", StringComparison.Ordinal) ? file : "Scripts/" + file;

    private void ProjectFilesPanel(UiRect area, IStudioProject project)
    {
        float x = area.X + 10, y = area.Y, width = area.Width - 20;
        Label(new(x + 5, y, width - 92, 42), "Project files", Text, 15);
        if (Button(new(x + width - 80, y + 7, 78, 28), "Node", Icon.Plus, enabled: !EditingCode, hint: "Add a scene node"))
        {
            string name = Editor.UniqueName("Entity");
            Editor.Add(new SceneNode(name, "Entity", new(new(480, 320, 0))));
            _showLayout = true;
            Reveal();
        }
        int visible = Math.Max(1, (int)((area.Height - 46) / 31));
        int count = project.Scripts.Length + project.Assets.Length;
        if (Over(area)) _fileStart -= (int)MathF.Round(_ui.GetMouseWheel() * 3);
        _fileStart = Math.Clamp(_fileStart, 0, Math.Max(0, count - visible));
        y += 42;
        for (int i = _fileStart; i < Math.Min(count, _fileStart + visible); i++, y += 31)
        {
            bool script = i < project.Scripts.Length;
            string file = script ? project.Scripts[i] : project.Assets[i - project.Scripts.Length];
            var row = new UiRect(x, y, width, 29);
            var edit = Interact(row, (script ? "Edit " : "Copy path ") + file, !project.Busy,
                hint: script ? "Edit Scripts/" + file : "Copy " + file);
            bool current = script && EditingCode && file == _script;
            FrameControl(row, edit, quiet: true, selected: current);
            if (script) Label(new(x, y, 37, 29), "C#", Blue, 13, UiItemHorizontalAlign.Center);
            else Glyph(Icon.Key, x + 18, y + 15, Gold);
            Label(new(x + 40, y, width - 44, 29), file, current ? Mint : Text, 13);
            if (!edit.Activated) continue;
            if (script)
            {
                if (!current) LeaveScript(() => OpenScript(project, file));
            }
            else { _ui.SetClipboardText(file); Report("Copied " + file); }
        }
        if (visible < count)
        {
            float step = (area.Height - 45) / count;
            Box(new(area.X + area.Width - 7, area.Y + 42 + step * _fileStart, 3, step * visible), Edge, 1);
        }
    }

    public void EditScript(string file)
    {
        var project = ActiveProject ?? throw new InvalidOperationException("Open a C# project first.");
        if (!project.Scripts.Contains(file)) throw new FileNotFoundException("Unknown project script.", file);
        LeaveScript(() => OpenScript(project, file));
    }

    private void OpenScript(IStudioProject project, string file)
    {
        if (Editor.Modified)
        {
            Report("Save the scene before editing a script.", true);
            return;
        }
        try
        {
            var snapshot = project.ReadScript(file);
            bool plain = file.StartsWith("Film/", StringComparison.Ordinal) && !file.EndsWith(".cs", StringComparison.Ordinal);
            bool json = plain && file.EndsWith(".json", StringComparison.OrdinalIgnoreCase);
            var options = new UiCodeEditorOptions(plain ? UiCodeLanguage.PlainText : UiCodeLanguage.CSharp, Wrap: plain && !json);
            if (!json && snapshot.Text.Length > options.MaxLength)
                throw new InvalidDataException("This script exceeds the editor's text limit.");
            string text = snapshot.Text.ReplaceLineEndings("\n").Replace("\t", "    ");
            // The editable view includes indentation that is not part of the stored film.
            if (json) options = options with { MaxLength = checked(text.Length + options.MaxLength) };
            if (text.Length > options.MaxLength) throw new InvalidDataException("This script exceeds the editor's text limit.");
            CloseScript();
            _script = file;
            _source = _originalSource = text;
            _sourceRevision = snapshot.Revision;
            _code = new(SourceLabel(file), new(() => _source, changed => _source = changed), options);
            Report("Opened " + SourceLabel(file));
        }
        catch (Exception error) when (Recoverable(error)) { Report(error.Message, true); }
    }

    private void CloseScript()
    {
        _code?.Dispose();
        _code = null;
        _source = _originalSource = _sourceRevision = _script = "";
    }

    private void LeaveScript(Action next)
    {
        void Continue() { CloseScript(); next(); }
        if (!ScriptModified) { Continue(); return; }
        Choose("Unsaved source changes", ["Keep editing", "Save and continue", "Discard and continue"], i =>
        {
            if (i == 2 || (i == 1 && SaveScript())) Continue();
        });
    }

    public bool SaveScript()
    {
        if (!ScriptModified) return true;
        try
        {
            _sourceRevision = ActiveProject!.SaveScript(_script, _sourceRevision, _source);
            _originalSource = _source;
            Report("Saved " + SourceLabel(_script));
            return true;
        }
        catch (Exception error) when (Recoverable(error))
        {
            Report(error.Message, true);
            return false;
        }
    }

    private void ScriptBar(float x, float y, float width, IStudioProject project)
    {
        if (width < 365) return;
        string file = _script;
        if (Button(new(x + width - 95, y, 78, 30), "Reload", enabled: !project.Busy, hint: "Reopen the script on disk"))
            LeaveScript(() => OpenScript(project, file));
        bool stale = _sourceRevision != project.Revision;
        Label(new(x + 208, y, width - 314, 30), file + (ScriptModified ? "  *" : "") + (stale ? "   /   Changed on disk" : ""),
            stale ? Gold : Text, 13);
    }

    private void ScriptArea(UiRect r)
    {
        if (_code == null || r.Width < 60 || r.Height < 35) return;
        _code.Options = _code.Options with { Width = r.Width - 2, Height = r.Height - 2 };
        _ui.SetCursorScreenPos(new(r.X + 1, r.Y + 1));
        _ui.BeginDisabled(_dialog != null);
        try { _code.Render(_ui); }
        finally { _ui.EndDisabled(); }
    }
}
