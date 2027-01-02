using System.Diagnostics;
using System.Text.Json;
using Duxel.Game;

namespace Duxel.GameStudio.Projects;

/// <summary>Bridge between the editor and the MCP server. Only the latest captured frame is
/// shared. Compiling and running a C# game always requires a separate, explicit action.</summary>
internal sealed partial class ProjectSession : IStudioFilmProject
{
    private readonly StudioWorkspace _workspace;
    private readonly string _project;
    private readonly FileSystemWatcher _watcher;
    private readonly CancellationTokenSource _stop = new();
    private Task<string>? _action;
    private volatile PlayerBuild? _lastBuild;
    private WebPreview? _preview;
    private DateTime _last;
    private long _nextFrameCheck;
    private int _changed = 1;
    private (string, bool)? _message;

    public string ScenePath { get; }
    public string Revision { get; private set; } = "";
    public string[] Scripts { get; private set; } = [];
    public string[] Assets { get; private set; } = [];
    public StudioProjectFrame? Frame { get; private set; }
    public bool Busy => _action != null;
    public bool HasTest { get; private set; }

    public string BuildDetails() => JsonSerializer.Serialize(new
    {
        host = PlayerCompiler.HostBuild,
        lastPlayer = _lastBuild is { } b ? new { b.Revision, b.Target, b.Sha256, b.BuildInfo.Player, b.BuildInfo.OutputSha256 } : null
    }, JsonSerializerOptions.Web);
    public string McpConfig(bool allowCode) => ProjectCommand.McpConfig(_workspace.Root, allowCode);

    public ProjectSession(string folder)
    {
        folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        _project = ProjectPath.Project(Path.GetFileName(folder));
        _workspace = new(Path.GetDirectoryName(folder)!, true);
        ScenePath = StudioWorkspace.Child(_workspace.Folder(_project), ProjectFiles.ScenePath);
        _watcher = new(folder) { IncludeSubdirectories = true };
        _watcher.Created += Changed;
        _watcher.Deleted += Changed;
        _watcher.Changed += Changed;
        _watcher.Renamed += Changed;
        _watcher.Error += (_, _) => Interlocked.Exchange(ref _changed, 1);
        _watcher.EnableRaisingEvents = true;
        Poll();
    }

    private void Changed(object sender, FileSystemEventArgs args) => Interlocked.Exchange(ref _changed, 1);

    public static void RememberFrame(StudioWorkspace workspace, ProjectFiles files, PlayRun run)
    {
        if (run.ImagePath == null) return;
        var result = run.Report.Result;
        var last = result.Observations[^1];
        var frame = new StudioProjectFrame(Path.GetFileName(run.ImagePath), files.Revision, run.Build.Target,
            result.Passed, last.Tick, result.Observations.Length,
            last.State.Take(8).Select(p => $"{p.Key}  {p.Value:0.##}").ToArray());
        string path = FramePath(workspace, files.Name);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(frame));
            File.Move(temp, path, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private static string FramePath(StudioWorkspace workspace, string project) =>
        StudioWorkspace.Child(workspace.Output, FrameName(project));

    private static string FrameName(string project) => project + ".preview.json";

    public void Poll()
    {
        try
        {
            if (_action is { IsCompleted: true } finished)
            {
                _action = null;
                _nextFrameCheck = 0;
                bool wasFilm = _filmCancel != null;
                if (wasFilm)
                {
                    _filmCancel!.Dispose();
                    _filmCancel = null;
                    _progress = null;
                    Interlocked.Exchange(ref _changed, 1);
                }
                _message = finished.IsCanceled && wasFilm ? ("Film operation cancelled.", false) :
                    (finished.GetAwaiter().GetResult(), false);
            }
            if (Interlocked.Exchange(ref _changed, 0) != 0)
            {
                _nextFrameCheck = 0;
                var current = _workspace.Read(_project);
                if (Revision != "" && Revision != current.Revision)
                    _message = ("Project changed. Reload to update scene nodes from disk.", false);
                Revision = current.Revision;
                InspectFilm(current);
                HasTest = current.Files.ContainsKey(ProjectFiles.TestPath);
                Assets = current.Files.Keys.Where(p => p.StartsWith("Assets/", StringComparison.Ordinal))
                    .Order(StringComparer.Ordinal).ToArray();
                Scripts = current.Files.Keys.Where(p => p.StartsWith("Scripts/", StringComparison.Ordinal))
                    .Select(p => p["Scripts/".Length..]).Order(StringComparer.Ordinal).ToArray();
            }
            RefreshFilmOutput();
            // Another process can also write this record. Look for it at the same rate as a film render,
            // not on every presented frame.
            long now = Environment.TickCount64;
            if (now < _nextFrameCheck) return;
            _nextFrameCheck = now + 400;
            // Most projects have no record yet. Test for it first, because the link check throws on a missing file.
            if (!File.Exists(Path.Combine(_workspace.Output, FrameName(_project)))) { Frame = null; _last = default; return; }
            string path = FramePath(_workspace, _project);
            var stamp = File.GetLastWriteTimeUtc(path);
            if (stamp == _last) return;
            _last = stamp;
            var next = JsonSerializer.Deserialize<StudioProjectFrame>(File.ReadAllBytes(path));
            if (next == null || string.IsNullOrEmpty(next.Image) || !next.Image.StartsWith(_project + "-", StringComparison.Ordinal)
                || !next.Image.EndsWith(".png", StringComparison.Ordinal) || next.Observations == null ||
                next.Image.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_' or '.')))
                throw new InvalidDataException("Invalid preview record.");
            string image = StudioWorkspace.Child(StudioWorkspace.Child(_workspace.Output, "captures"), next.Image);
            Frame = next with { Image = image };
        }
        catch (Exception error) when (error is BuildFailure or IOException or ArgumentException or InvalidOperationException
            or UnauthorizedAccessException or JsonException or InvalidDataException or TimeoutException or System.ComponentModel.Win32Exception)
        {
            _message = (error.Message, true);
            if (error is IOException) Interlocked.Exchange(ref _changed, 1);
        }
    }

    public (string Message, bool Error)? TakeMessage()
    {
        var message = _message;
        _message = null;
        return message;
    }

    public (string Text, string Revision) ReadScript(string file)
    {
        if (ProjectPath.IsFilm(file))
        {
            var bytes = _filmText[SourcePath(file)];
            return (FilmJsonText.IsAsset(file) ? FilmJsonText.ForEditor(bytes) :
                ProjectFiles.Utf8.GetString(bytes).TrimStart('\uFEFF'), Revision);
        }
        using var lease = _workspace.Lock(_project);
        var files = _workspace.Read(_project);
        return (files.ReadText(SourcePath(file)), files.Revision);
    }

    public string SaveScript(string file, string revision, string text)
    {
        using var lease = _workspace.Lock(_project);
        try
        {
            string path = SourcePath(file);
            if (FilmJsonText.IsAsset(path))
                text = ProjectFiles.Utf8.GetString(FilmJsonText.Compact(ProjectFiles.Utf8.GetBytes(text)));
            if (path == FilmStarters.Document) ValidateTimeline(text);
            var files = _workspace.Edit(_project, revision, [new(path, text)], null);
            Revision = files.Revision;
            InspectFilm(files);
            return Revision;
        }
        catch (RevisionConflict e)
        {
            throw new IOException("Project changed on disk. Copy your edits before reloading the script.", e);
        }
    }

    public IDisposable LockForSave() => _workspace.Lock(_project);

    public void Start(StudioProjectAction action)
    {
        if (Busy) throw new InvalidOperationException("A game build is already running.");
        _action = Task.Run(async () =>
        {
            using var lease = _workspace.Lock(_project);
            var files = _workspace.Read(_project);
            if (action is StudioProjectAction.Preview or StudioProjectAction.Test)
            {
                bool replay = action == StudioProjectAction.Test;
                var test = await PlayerCompiler.TestAsync(_workspace, files, false,
                    replay ? files.PlayTest() : [new GameStep()], true, _stop.Token);
                _lastBuild = test.Build;
                var report = test.Report.Result;
                if (report.Mismatches is [var first, ..])
                    throw new InvalidDataException($"Step {first.Step}: {first.Key} expected {first.Expected}, got {first.Actual?.ToString() ?? "no value"}.");
                var status = replay ? $"{report.Observations.Length} test steps passed." :
                    $"Captured {files.Name} at tick {report.Observations[0].Tick}.";
                return $"{status}   {test.Build.BuildInfo.Summary()}";
            }
            var target = action switch
            {
                StudioProjectAction.Publish => PlayerTarget.Native,
                StudioProjectAction.Web => PlayerTarget.Web,
                _ => PlayerTarget.Managed
            };
            var result = await PlayerCompiler.BuildAsync(_workspace, files, target, _stop.Token);
            _lastBuild = result;
            string versions = result.BuildInfo.Summary();
            if (target == PlayerTarget.Native) return $"NativeAOT   {versions}   {result.DirectoryPath}";
            if (target == PlayerTarget.Web)
            {
                _stop.Token.ThrowIfCancellationRequested();
                _preview?.Dispose();
                _preview = new WebPreview(result, _workspace.Folder(_project));
                using var browser = Process.Start(new ProcessStartInfo(_preview.Url) { UseShellExecute = true });
                return $"Web   {versions}   {_preview.Url}   {result.DirectoryPath}";
            }
            using var player = Process.Start(new ProcessStartInfo(result.Executable)
                { WorkingDirectory = result.DirectoryPath, UseShellExecute = false })
                ?? throw new InvalidOperationException("Unable to start the player.");
            return $"Started   {versions}   {result.Executable}";
        });
    }

    public void Dispose()
    {
        _watcher.Dispose();
        _stop.Cancel();
        try { _action?.GetAwaiter().GetResult(); }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        finally { _preview?.Dispose(); _filmCancel?.Dispose(); _stop.Dispose(); }
    }
}
