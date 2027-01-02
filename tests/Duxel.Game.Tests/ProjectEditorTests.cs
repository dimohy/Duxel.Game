using Duxel.Core;
using Duxel.Game;
using Duxel.Game.Content;
using Duxel.Platform.Linux;
using Duxel.Platform.Windows;
using Duxel.GameStudio;

internal static partial class Program
{
    private class TestProject(string path) : IStudioProject
    {
        public string ScenePath => path;
        public string Revision { get; set; } = "version1";
        public string[] Scripts { get; } = ["Game.cs", "Runner.cs"];
        public string[] Assets { get; } = ["Assets/World.dxv"];
        public bool Busy => false;
        public bool HasTest => true;
        public string McpConfig(bool allowCode) => allowCode ? "trusted" : "edit-only";
        public string BuildDetails() => "studio-and-player";
        public StudioProjectFrame? Frame => null;
        public string Source = "// This is the first script.";
        public (string Text, string Revision) ReadScript(string file) => (Source, Revision);
        public string SaveScript(string file, string revision, string text)
        {
            if (Revision != revision) throw new IOException("Changed in Studio MCP.");
            Source = text;
            return Revision = "version2";
        }
        public StudioProjectAction? Action;
        public void Start(StudioProjectAction action) => Action = action;
        public void Poll() { }
        public void Dispose() { }
        public (string Message, bool Error)? TakeMessage() => null;
        public IDisposable LockForSave() => new MemoryStream();
    }

    private sealed class StudioClipboard : IUiClipboard
    {
        private string _value = "";
        public string GetText() => _value;
        public void SetText(string text) => _value = text;
    }

    private sealed class TestBrowser(TestProject project) : IStudioProjects
    {
        public IReadOnlyList<StudioStarter> Starters => [new("voxel", "Tidekeep  ·  C# voxels")];
        public readonly List<(string Path, string? Starter)> Requests = [];
        public IStudioProject Open(string path, string? starter)
        {
            Requests.Add((path, starter));
            return project;
        }
    }

    private static void ProjectEditorTests(string output)
    {
        string path = Path.Combine(output, "script-test.yaml");
        var project = new TestProject(path);
        var editor = new SceneEditor(new("Scripted", [new("Player", "Custom", new(new(12, 16, 0))) { Behavior = "Runner" }]));
        editor.Save(path);
        var browser = new TestBrowser(project);
        using var screen = new StudioScreen(new(StudioScenes.New("Grove")), output) { Projects = browser };
        var font = GameWindow.Options(screen, "Project input").Font;
        using var linux = OperatingSystem.IsLinux() ? new LinuxPlatformTextBackend() : null;
        using var context = Context();
        var clipboard = new StudioClipboard();
        context.SetClipboard(clipboard);
        context.SetPlatformTextBackend(linux == null ? WindowsPlatformTextBackend.Instance : linux);
        context.SetDirectTextEnabled(true);
        context.SetDirectTextPrimaryFontPath(font.PrimaryFontPath);
        context.SetDirectTextSecondaryFontPath(font.SecondaryFontPath);
        context.SetDirectTextBaseFontSize(font.FontSize);
        context.SetTypographyFonts(font.Typography);
        var idle = new UiInputState(new(-20, -20), false, false, false, false, false, false, 0, 0, [], [], default, default);
        void Frame(UiInputState? state = null)
        {
            context.NewFrame(new(1f / 60, new(1440, 900), new(1, 1)), state ?? idle, new(0, 0, 1440, 900), UiTextSettings.Default);
            context.Render(screen);
            using var data = context.GetDrawData();
        }
        void Click(int x, int y)
        {
            var pos = idle with { MousePosition = new(x, y) };
            Frame(pos with { LeftMousePressed = true, LeftMouseDown = true });
            Frame(pos with { LeftMouseReleased = true });
        }
        void Key(UiKey key, KeyModifiers mods = KeyModifiers.None)
        {
            Frame(idle with { KeyEvents = [new(key, true, mods)], Modifiers = mods });
            Frame(idle with { KeyEvents = [new(key, false, mods)] });
        }

        Frame();
        Key(UiKey.N, KeyModifiers.Ctrl);
        Key(UiKey.Tab, KeyModifiers.Shift);
        Key(UiKey.Enter);
        Frame();
        Key(UiKey.Enter);
        Frame();
        Check(browser.Requests is [{ Starter: "voxel" }] && screen.Project == project && project.Action == null,
            "Ctrl+N creates the selected C# starter without running it");
        Key(UiKey.O, KeyModifiers.Ctrl);
        Frame();
        Key(UiKey.Enter);
        Frame();
        Check(browser.Requests.Count == 2 && browser.Requests[1] == (Path.GetFullPath(path), null) && screen.Project == project,
            "Ctrl+O recognizes a project from its scene path");
        editor = screen.Editor;
        Click(365, 75);
        Check(screen.Error == null && !screen.Playing && screen.Editor.Selected?.Behavior == "Runner",
            "Scene layout accepts project-specific behavior names");
        Key(UiKey.F5);
        Check(project.Action == StudioProjectAction.Play && !screen.Playing, "F5 uses the compiled C# project");
        Click(805, 27);
        Check(project.Action == StudioProjectAction.Web, "Web button publishes a browser player");
        Click(715, 27);
        Check(project.Action == StudioProjectAction.Publish, "Publish button chooses NativeAOT");
        Click(842, 76);
        Key(UiKey.Enter);
        Check(clipboard.GetText() == "edit-only", "MCP copy defaults to authoring with code execution disabled");
        Click(842, 76);
        Key(UiKey.DownArrow);
        Key(UiKey.Enter);
        Check(clipboard.GetText() == "trusted", "Copy settings for a trusted C# workspace on request");
        Click(842, 76);
        Key(UiKey.DownArrow);
        Key(UiKey.DownArrow);
        Key(UiKey.Enter);
        Check(clipboard.GetText() == "studio-and-player" && project.Action == StudioProjectAction.Publish,
            "Copy build details from the MCP menu without starting a player");
        Click(920, 76);
        Check(project.Action == StudioProjectAction.Test, "Replay the same project test as the MCP client");
        Click(996, 76);
        Check(project.Action == StudioProjectAction.Preview, "Capture button requests a fresh player frame");
        Click(420, 76);
        Check(screen.EditingCode && !screen.ScriptModified, "Open a C# file from the project toolbar");
        Click(445, 122);
        Frame(idle with { CharEvents = [new('w'), new('r')] });
        Frame();
        Check(screen.ScriptModified && !editor.Modified, "Typing in a script never moves a scene node");
        Click(805, 27);
        Check(project.Action == StudioProjectAction.Preview && screen.ScriptModified,
            "Web export waits for the same saved project revision as desktop");
        Key(UiKey.S, KeyModifiers.Ctrl);
        Check(!screen.ScriptModified && project.Source.Contains("wr") && screen.CanClose(), "Ctrl+S saves only the C# buffer");
        string saved = project.Source;
        Click(445, 122); // restore the editor focus after activating a toolbar button
        Frame(idle with { CharEvents = [new('x')] });
        Frame();
        project.Revision = "other-editor";
        Key(UiKey.S, KeyModifiers.Ctrl);
        Check(screen.ScriptModified && screen.Error == "Changed in Studio MCP." && project.Source == saved && !screen.CanClose(),
            "Preserve the unsaved script on a concurrent edit and ask before closing");
        File.Delete(path);
    }
}
