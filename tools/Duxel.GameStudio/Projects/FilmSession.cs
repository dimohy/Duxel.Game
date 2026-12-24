using System.Text.Json;
using Duxel.Game;
using Duxel.Game.Content;

namespace Duxel.GameStudio.Projects;

internal sealed partial class ProjectSession
{
    private readonly Dictionary<string, byte[]> _filmText = new(StringComparer.Ordinal);
    private CancellationTokenSource? _filmCancel;
    private volatile string? _progress;
    private volatile StudioFilmOutput? _result;
    private DateTime _filmWrite;
    private long _nextFilmCheck;
    public bool HasFilm { get; private set; }
    public bool CanPrepareSound => FilmPreparation.Configured;
    public bool CanBake => BlenderImport.Configured;
    private string? _plateProblem;
    public string? ExportProblem => _plateProblem ??
        (LastFilm is { UsesProxyPlates: true } still && still.Revision == Revision
            ? "Bake full-size plates before exporting." : null);
    public bool CanExport => OperatingSystem.IsWindowsVersionAtLeast(6, 2) && ExportProblem == null;
    public FilmDocument? FilmPlan { get; private set; }
    public string? FilmProblem { get; private set; }
    public string[] FilmSources { get; private set; } = [];
    public StudioFilmOutput? LastFilm => _result;
    public string? FilmProgress => _progress;

    private string SourcePath(string file)
    {
        if (!ProjectPath.IsFilm(file)) return "Scripts/" + file;
        if (!FilmSources.Contains(file)) throw new InvalidDataException("Choose an editable source in this film.");
        return file;
    }

    internal static FilmDocument ValidateTimeline(string text)
    {
        FilmDocument plan;
        try { plan = FilmProject.Parse(text); }
        catch (JsonException e) { throw new InvalidDataException($"Check film.json. {e.Message}", e); }
        _ = new FilmFormat(plan.Width, plan.Height, plan.FrameRate, plan.Frames, plan.TickRate);
        if (plan.Scenes is not { Length: > 0 } || plan.Captions == null || plan.Audio == null ||
            plan.Labels == null || plan.Scenes.Any(s => s == null || string.IsNullOrWhiteSpace(s.Name) ||
                s.Start < 0 || s.End <= s.Start || s.End > plan.Frames) ||
            plan.Captions.Any(c => c == null || c.Start < 0 || c.End <= c.Start ||
                c.End > plan.Frames || string.IsNullOrWhiteSpace(c.Text)))
            throw new InvalidDataException("Check the shot list, cue text and frame ranges in film.json.");
        return plan;
    }

    private void InspectFilm(ProjectFiles files)
    {
        FilmProblem = null;
        _plateProblem = null;
        FilmPlan = null;
        FilmSources = [];
        _filmText.Clear();
        HasFilm = files.Files.ContainsKey(FilmStarters.Document);
        if (!HasFilm) { _result = null; return; }
        FilmSources = files.Files.Keys.Where(k => ProjectPath.IsFilm(k) &&
                !k.EndsWith(".plate.json", StringComparison.OrdinalIgnoreCase) &&
                Path.GetExtension(k).ToLowerInvariant() is ".cs" or ".txt" or ".json" or ".py" or ".glsl" or ".vert" or ".frag")
            .OrderBy(k => k switch
            {
                "Film/Assets/dialogue.txt" => 0, FilmStarters.Document => 1, "Film/Assets/voice.json" => 2,
                "Film/Assets/score.json" => 3, FilmStarters.Script => 4, _ => 5
            }).ThenBy(k => k, StringComparer.Ordinal).ToArray();
        // Open the text from the displayed revision, even while a long MCP job holds
        // the write lease. SaveScript must still acquire the lease and check this revision.
        foreach (var source in FilmSources) _filmText.Add(source, files.Files[source]);
        try { FilmPlan = ValidateTimeline(files.ReadText(FilmStarters.Document)); }
        catch (Exception e) when (e is InvalidDataException or ArgumentException or OverflowException)
        { FilmProblem = e.Message; }
        if (FilmPlan is { } plan) _plateProblem = CheckPlates(files, plan);
        RefreshFilmOutput(true);
    }

    // A custom IFilmScript can mount another plate root. Check the declared files here.
    // FilmSequence checks the actual mount when the script opens the film and each PNG hash when it reads the frame.
    private static string? CheckPlates(ProjectFiles files, FilmDocument plan)
    {
        var target = new FilmFormat(plan.Width, plan.Height, plan.FrameRate, plan.Frames, plan.TickRate);
        foreach (var shot in plan.Scenes)
        {
            if (shot.Plate == null) continue;
            if (!files.Files.TryGetValue("Film/Assets/" + shot.Plate, out var bytes))
                return $"Bake {shot.Name} before exporting. Missing {shot.Plate}.";
            FilmFormat source;
            try { source = FilmPlate.ReadFormat(bytes); }
            catch (Exception error) when (error is InvalidDataException or JsonException)
            { return $"Check the plate for {shot.Name}. {error.Message}"; }
            try { FilmPlate.ValidateShot(shot, source, target); }
            catch (InvalidDataException error) { return error.Message; }
        }
        return null;
    }

    // MCP publishes a completed render by renaming its directory outside the editable project.
    // The source watcher cannot see that operation, and a preview alone does not alter Revision.
    private void RefreshFilmOutput(bool force = false)
    {
        long now = Environment.TickCount64;
        if (!HasFilm || !force && (Busy || now < _nextFilmCheck)) return;
        _nextFilmCheck = now + 400;
        string folder = StudioWorkspace.Child(StudioWorkspace.Child(_workspace.Output, "films"), _project);
        var stamp = Directory.GetLastWriteTimeUtc(folder);
        if (!force && stamp == _filmWrite) return;
        var latest = LatestFilm(folder);
        _filmWrite = stamp;
        if (latest != null || !File.Exists(_result?.Image)) _result = latest;
    }

    private StudioFilmOutput? LatestFilm(string folder)
    {
        if (!Directory.Exists(folder)) return null;
        foreach (var dir in new DirectoryInfo(folder).EnumerateDirectories().Where(d =>
            !d.Attributes.HasFlag(FileAttributes.ReparsePoint) && Guid.TryParseExact(d.Name, "N", out _))
            .OrderByDescending(d => d.LastWriteTimeUtc))
        {
            string record = StudioWorkspace.Child(dir.FullName, "render.json");
            string image = StudioWorkspace.Child(dir.FullName, "frame.png");
            if (!File.Exists(record) || !File.Exists(image)) continue;
            var run = JsonSerializer.Deserialize<FilmRun>(File.ReadAllBytes(record), JsonSerializerOptions.Web);
            if (run?.Result == null || run.Revision != Revision || run.Project != _project || run.RunId != dir.Name)
                continue;
            string? FileIfPresent(string name)
            {
                var path = StudioWorkspace.Child(dir.FullName, name);
                return File.Exists(path) ? path : null;
            }
            return new(run.Revision, image, FileIfPresent("movie.mp4"), FileIfPresent("movie.srt"),
                run.Result.Poster ?? run.Result.Start) { UsesProxyPlates = run.Result.UsesProxyPlates };
        }
        return null;
    }

    public void CancelFilm() => _filmCancel?.Cancel();

    public void StartFilm(StudioFilmAction action, int frame)
    {
        if (Busy) throw new InvalidOperationException("A Studio operation is already running.");
        if (action is StudioFilmAction.Shot or StudioFilmAction.Movie && ExportProblem is { } issue)
            throw new InvalidOperationException(issue);
        var plan = FilmPlan ?? throw new InvalidDataException("Open a valid film project.");
        if (!Enum.IsDefined(action) || (uint)frame >= plan.Frames) throw new ArgumentOutOfRangeException(nameof(frame));
        var shot = plan.Scenes.LastOrDefault(s => s.Start <= frame && s.End > frame) ??
            throw new InvalidDataException("No shot at that position.");
        string revision = Revision;
        _filmCancel = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        var token = _filmCancel.Token;
        _progress = $"{action}…";
        _action = Task.Run(async () =>
        {
            using var lease = _workspace.Lock(_project);
            var files = _workspace.Read(_project, revision);
            token.ThrowIfCancellationRequested();
            if (action is StudioFilmAction.Voice or StudioFilmAction.Score or StudioFilmAction.Mix)
            {
                await FilmPreparation.RunAsync(_workspace, files, action.ToString().ToLowerInvariant(), 14400, token);
                return $"{action} ready. See Film/Assets.";
            }
            if (action is StudioFilmAction.Bake or StudioFilmAction.BakeAll)
            {
                FilmScene[] scenes = action == StudioFilmAction.Bake ? [shot] :
                    plan.Scenes.Where(s => s.Plate != null || s.Blender != null).ToArray();
                if (scenes.Length == 0) throw new InvalidDataException("Select a plate or a model with a Blender source.");
                var jobs = scenes.Select(scene => Builder(files, scene)).ToArray();
                if (jobs.GroupBy(j => j.Destination, StringComparer.OrdinalIgnoreCase).Any(g => g.Distinct().Skip(1).Any()))
                    throw new InvalidDataException("Multiple Blender settings would overwrite the same output.");
                jobs = jobs.Distinct().ToArray();
                for (int i = 0; i < jobs.Length; i++)
                {
                    string label = $"{i + 1}/{jobs.Length}  {Path.GetFileName(jobs[i].Destination)}";
                    _progress = label;
                    await BlenderImport.RunAsync(_workspace, files, jobs[i], 86400, token,
                        (done, total) => _progress = $"{label}   {done}/{total}");
                    files = _workspace.Read(_project);
                }
                return $"Baked {jobs.Length} shots.";
            }
            FilmRequest request = action switch
            {
                StudioFilmAction.Preview => new(FilmAction.Preview, frame) { AllowProxyPlates = true },
                StudioFilmAction.Shot => new(FilmAction.Render, shot.Start, shot.End - shot.Start, frame),
                StudioFilmAction.Movie => new(FilmAction.Render, Poster: frame),
                _ => throw new ArgumentOutOfRangeException(nameof(action))
            };
            var run = await PlayerCompiler.FilmAsync(_workspace, files, request, null, 86400, token,
                (done, total) => _progress = $"{action}   {done}/{total} frames");
            _result = new(run.Revision, run.ImagePath!, run.MoviePath, run.SubtitlePath, frame)
            {
                UsesProxyPlates = run.Result.UsesProxyPlates
            };
            if (run.Result.UsesProxyPlates) return $"Proxy preview at frame {frame}. Bake full-size plates before exporting.";
            return action == StudioFilmAction.Preview ? $"Preview ready at frame {frame}." :
                $"Saved {run.Result.Count} frames. Copy the movie path to open the result.";
        });
    }

    private static BlenderRequest Builder(ProjectFiles files, FilmScene shot)
    {
        if (shot.Blender is { } source)
        {
            bool model = shot.Model != null;
            if (shot.Sequence != null || model == (shot.Plate != null) ||
                !files.Files.ContainsKey("Film/Assets/" + source.Input))
                throw new InvalidDataException("Provide the Blender source and a single model or plate target.");
            if (!model && (source.First == null || source.Last == null || source.Step <= 0 ||
                ((long)source.Last.Value - source.First.Value) / source.Step + 1 < (long)shot.FirstImage + shot.End - shot.Start))
                throw new InvalidDataException("The selected Blender frames do not cover the whole shot.");
            return new(source.Input, shot.Model ?? shot.Plate!, model ? "glb" : "plate", source.First, source.Last,
                source.Step, source.Camera, true, source.BakeColors, source.TextureSize, source.RenderQuality, source.Denoise);
        }
        const string suffix = ".plate.json";
        if (shot.Plate == null || !shot.Plate.EndsWith(suffix, StringComparison.Ordinal) || shot.FirstImage != 0)
            throw new InvalidDataException("Bake needs a .plate.json scene starting at the first image.");
        string stem = shot.Plate[..^suffix.Length];
        var candidates = new[] { stem + ".blend", stem + ".py" }
            .Where(p => files.Files.ContainsKey("Film/Assets/" + p)).ToArray();
        if (candidates.Length != 1)
            throw new InvalidDataException($"Provide one {stem}.blend or {stem}.py in Film/Assets.");
        return new(candidates[0], shot.Plate, "plate", 1, shot.End - shot.Start, 1, null, true);
    }
}
