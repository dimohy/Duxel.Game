using Duxel.Core;
using Duxel.Game;
using Duxel.Game.Content;

namespace Duxel.GameStudio;

public enum StudioProjectAction { Preview, Play, Publish, Test, Web }

public sealed record StudioProjectFrame(string Image, string Revision, string Target, bool Passed, long Tick,
    int Steps, string[] Observations);

/// <summary>Studio consumes snapshots from a separate player process. Opening a project never runs its scripts.</summary>
public sealed record StudioStarter(string Id, string Title);

public interface IStudioProjects
{
    IReadOnlyList<StudioStarter> Starters { get; }
    /// <summary>Return null for a standalone scene file. A non-null starter creates a new project.</summary>
    IStudioProject? Open(string path, string? starter);
}

public interface IStudioProject : IDisposable
{
    string ScenePath { get; }
    string Revision { get; }
    string[] Scripts { get; }
    string[] Assets { get; }
    bool HasTest { get; }
    string McpConfig(bool allowCode);
    string? BuildDetails() => null;
    (string Text, string Revision) ReadScript(string file);
    string SaveScript(string file, string revision, string text);
    bool Busy { get; }
    StudioProjectFrame? Frame { get; }
    void Start(StudioProjectAction action);
    void Poll();
    (string Message, bool Error)? TakeMessage();
    IDisposable LockForSave();
}

public sealed partial class StudioScreen
{
    private IStudioProject? _project;
    public IStudioProjects? Projects { get; init; }
    public IStudioProject? Project { get => _project; init => _project = value; }
    private IStudioProject? ActiveProject => Project != null && string.Equals(Editor.FilePath, Project.ScenePath,
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) ? Project : null;
    private bool _showLayout;
    private string? _framePath;
    private UiImageTexture? _frameImage;
    public bool ShowingProjectFrame => !_showLayout && ActiveProject?.Frame?.Image == _framePath && _frameImage != null;

    private void ProjectAction(StudioProjectAction action)
    {
        if (ActiveProject is not { } project || project.Busy) return;
        EndDrag();
        if (Editor.Modified || ScriptModified)
        {
            Report(ScriptModified ? "Save the C# file before running." : "Save the scene before running.", true);
            return;
        }
        if (action is StudioProjectAction.Preview or StudioProjectAction.Test) { CloseScript(); _showLayout = false; }
        project.Start(action);
        Report(action switch
        {
            StudioProjectAction.Test => "Running playtest.json…",
            StudioProjectAction.Preview => "Rendering the first frame…",
            StudioProjectAction.Publish => "Publishing a NativeAOT player…",
            StudioProjectAction.Web => "Publishing WebAssembly and opening a local preview…",
            _ => "Building the C# player…"
        });
    }

    private void PollProject()
    {
        if (!_ui.IsPresentationPass) return;
        if (ActiveProject is not { } project)
        {
            if (_frameImage != null) _canvas!.Images.Unload(_framePath!);
            _frameImage = null;
            _framePath = null;
            _project?.Dispose();
            _project = null;
            return;
        }
        project.Poll();
        if (project.TakeMessage() is { } update)
        {
            Report(update.Message, update.Error);
            if (update.Error) ShowConsole = true;
        }
        var path = project.Frame?.Image;
        if (_framePath != path)
        {
            if (_frameImage != null) _canvas!.Images.Unload(_framePath!);
            _frameImage = null;
            _framePath = path;
            try { if (path != null) _frameImage = _canvas!.Images.Load(path); }
            catch (Exception e) when (Recoverable(e)) { Report(e.Message, true); }
        }
        _ui.RequestFrameAt(_ui.GetTime() + (project.Busy ? .08 : .5));
    }

    private void ProjectBar(UiRect r, IStudioProject project)
    {
        Box(r, Surface);
        float x = r.X + 8, y = r.Y + 5;
        if (r.Width < 170) return;
        if (Button(new(x, y, 64, 30), "Game", selected: !_showLayout && !EditingCode)) LeaveScript(() => _showLayout = false);
        if (Button(new(x + 68, y, 64, 30), "Scene", selected: _showLayout && !EditingCode)) LeaveScript(() => _showLayout = true);
        if (r.Width >= 232 && Button(new(x + 136, y, 53, 30), "C#", selected: EditingCode, hint: "Open Scripts/Game.cs") && !EditingCode)
            OpenScript(project, "Game.cs");
        float end = r.X + r.Width;
        if (EditingCode)
        {
            ScriptBar(x, y, r.Width, project);
            return;
        }
        if (r.Width >= 530 && Button(new(end - 317, y, 61, 30), "MCP",
            hint: "Copy an MCP client configuration or inspect the engine build"))
        {
            var details = project.BuildDetails();
            string[] options = ["Copy settings for editing only", "Copy settings to run trusted C# too"];
            if (details != null) options = [.. options, "Copy Studio and player build details"];
            Choose("Studio and MCP", options, index =>
            {
                if (index == 2 && details != null)
                {
                    _ui.SetClipboardText(details);
                    Report("Copied the Studio build and the latest player build, if available.");
                    return;
                }
                _ui.SetClipboardText(project.McpConfig(index == 1));
                Report(index == 1 ? "MCP settings copied. C# runs with your account permissions." :
                    "MCP settings copied. Code execution is disabled.");
            });
        }
        if (r.Width >= 462 && Button(new(end - 249, y, 65, 30), "Test", enabled: !project.Busy && project.HasTest,
            hint: project.HasTest ? "Run playtest.json and capture the final frame" : "Add playtest.json to this project"))
            ProjectAction(StudioProjectAction.Test);
        if (r.Width >= 390 && Button(new(end - 177, y, 87, 30), "Capture", enabled: !project.Busy,
            hint: "Run trusted C# for one tick and capture the player"))
            ProjectAction(StudioProjectAction.Preview);
        if (r.Width >= 390 && Button(new(end - 85, y, 77, 30), "Reload", enabled: !project.Busy,
            hint: "Reload the scene from disk"))
            DiscardOr(() =>
            {
                try { Open(SceneEditor.Open(project.ScenePath)); }
                catch (Exception e) when (Recoverable(e)) { Report(e.Message, true); }
            });
        if (project is IStudioFilmProject { HasFilm: true })
        {
            if (r.Width >= 590 && Button(new(x + 193, y, 56, 30), "Film", hint: "Open the film workspace"))
                ShowFilm();
        }
        else if (r.Width >= 672)
        {
            Dot(x + 208, y + 15, 3.5f, project.Busy ? Gold : Mint);
            Label(new(x + 220, y, r.Width - 556, 30), project.Busy ? "Working…" : "C#   /   " +
                (project.Revision.Length >= 8 ? project.Revision[..8] : "Loading"), Muted, 13);
        }
    }

    private void ProjectFrame(UiRect r, IStudioProject project)
    {
        Box(r, Base);
        if (!_ui.IsPresentationPass) return;
        var frame = project.Frame;
        if (frame == null || _frameImage == null)
        {
            float cy = r.Y + r.Height * .5f;
            Label(new(r.X, cy - 65, r.Width, 40), Editor.Document.Name, Text, 24, UiItemHorizontalAlign.Center);
            Label(new(r.X, cy - 22, r.Width, 28), string.Join("    ", project.Scripts.Take(4)), Blue, 14, UiItemHorizontalAlign.Center);
            Label(new(r.X, cy + 15, r.Width, 28), project.Busy ? "Waiting for the player…" :
                "Choose Capture or run game_test with capture enabled.", Muted, 14, UiItemHorizontalAlign.Center);
            Label(new(r.X, cy + 47, r.Width, 28), "Only run C# projects you trust.", Gold, 13, UiItemHorizontalAlign.Center);
            return;
        }

        bool stale = frame.Revision != project.Revision || Editor.Modified;
        UiColor color = stale ? Gold : frame.Passed ? Mint : Coral;
        string status = stale ? "Earlier revision" : frame.Passed ? "Passed" : "Failed";
        float caption = r.Height > 155 ? 37 : 0;
        float scale = Math.Min((r.Width - 16) / _frameImage.Width, (r.Height - caption * 2 - 6) / _frameImage.Height);
        if (scale <= 0) return;
        float w = MathF.Floor(_frameImage.Width * scale), h = MathF.Floor(_frameImage.Height * scale);
        float left = MathF.Round(r.X + (r.Width - w) / 2), top = MathF.Round(r.Y + (r.Height - h) / 2);
        _draw.AddImage(_frameImage.TextureId, new(left, top), new(left + w, top + h), new(0, 0), new(1, 1), StudioCanvas.White);
        if (caption == 0) return;
        Dot(left + 8, top - 19, 3.7f, color);
        Label(new(left + 21, top - caption, w - 21, caption), status + "    /    " +
            (frame.Target == "native" ? "NativeAOT" : ".NET") + $"    /    Tick {frame.Tick}", color, 13);
        if (w >= 385) Label(new(left + w - 166, top - caption, 164, caption),
            $"{frame.Steps} test steps", Muted, 13, UiItemHorizontalAlign.Right);
        Label(new(left + 5, top + h, w - 10, caption), string.Join("      ", frame.Observations.Take((int)(w / 119))),
            Muted, 13);
    }

    // The scene tab is a layout view. Executable logic only runs in a C# player.
    private sealed class LayoutGame(SceneDocument document) : StudioGame(document)
    {
        public override string Controls => "Select a node or edit its transform";
        public override bool Update(GameTick time, GameInput input) => throw new InvalidOperationException("Use the compiled player.");
        public override void Draw(StudioCanvas graphics, bool playing)
        {
            graphics.Begin(Camera);
            graphics.Grid(Camera, 32);
            for (int i = 0; i < Document.Entities.Length; i++)
                if (Document.Entities[i].Visible) graphics.Prop(Document.Entities[i], Transforms[i], Seconds);
            VisibleCount = graphics.End();
        }
    }
}
