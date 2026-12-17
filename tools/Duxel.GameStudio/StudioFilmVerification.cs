using System.Text.Json;
using System.Text.Json.Serialization;
using Duxel.App;
using Duxel.GameStudio;
using Duxel.GameStudio.Projects;
using Duxel.Core;

/// <summary>Exercise the desktop timeline, editor binding and toolbar against a trusted test project.
/// This path is only enabled by --film-check with --allow-code. Ordinary captures never run a job.</summary>
internal sealed class StudioFilmVerification
{
    private sealed record Plan(string Revision, Step[] Steps);
    private sealed record Step(StudioFilmAction? Action = null, int Frame = 0,
        string? Source = null, string? Find = null, string? Replace = null);
    private enum Phase { Begin, Edit, Save, Reopen, Wait, Capture, Next }
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        NumberHandling = JsonNumberHandling.Strict,
        Converters = { new JsonStringEnumConverter<StudioFilmAction>(allowIntegerValues: false) }
    };
    private readonly Plan _plan;
    private readonly string _folder;
    private readonly DuxelFrameCapture _capture;
    private string _expected;
    private string? _oldImage, _savedText;
    private int _checkedUntil;
    private int _step;
    private int _settle = 4;
    private Phase _phase;
    private long _started;

    public StudioFilmVerification(string planPath, string folder, DuxelFrameCapture capture)
    {
        _plan = JsonSerializer.Deserialize<Plan>(File.ReadAllBytes(planPath), Json)
            ?? throw new InvalidDataException("Supply a film verification plan.");
        _folder = folder;
        _capture = capture;
        if (_plan.Revision is not { Length: 64 } || !_plan.Revision.All(char.IsAsciiHexDigitLower) ||
            _plan.Steps is not { Length: > 0 })
            throw new InvalidDataException("Provide the project revision and editor steps.");
        _expected = _plan.Revision;
        foreach (var step in _plan.Steps)
        {
            if (step == null || step.Frame < 0 || (step.Action == null
                    ? step.Source is not ("Film/Assets/film.json" or "Film/Assets/dialogue.txt") ||
                        string.IsNullOrEmpty(step.Find) || step.Replace == null || step.Find == step.Replace
                    : step.Source != null || step.Find != null || step.Replace != null || !Enum.IsDefined(step.Action.Value)))
                throw new InvalidDataException("Choose one toolbar action or a unique timeline or dialogue replacement per step.");
        }
    }

    private static string AfterSave(string file, string text)
    {
        if (!FilmJsonText.IsAsset(file)) return text;
        byte[] bytes = FilmJsonText.Compact(ProjectFiles.Utf8.GetBytes(text));
        return FilmJsonText.ForEditor(bytes);
    }

    // Check each batch before its first write. A sound provider can regenerate the timeline,
    // so plan the next batch against the actual revision after that operation.
    private void Preflight(IStudioFilmProject film, int frames)
    {
        var texts = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = _step; i < _plan.Steps.Length; i++)
        {
            var step = _plan.Steps[i];
            if (step.Frame >= frames)
                throw new InvalidDataException($"Step {i + 1} exceeds the current timeline.");
            if (step.Source is { } file)
            {
                if (!texts.TryGetValue(file, out var before))
                    before = film.ReadScript(file).Text.ReplaceLineEndings("\n").Replace("\t", "    ");
                int limit = new UiCodeEditorOptions().MaxLength;
                if (FilmJsonText.IsAsset(file)) limit = checked(limit + before.Length);
                string edited = StudioScreen.ApplyFilmEdit(before, step.Find!, step.Replace!, limit);
                string saved = AfterSave(file, edited);
                if (saved == before) throw new InvalidDataException($"Step {i + 1} only changes JSON formatting.");
                if (file == FilmStarters.Document)
                {
                    frames = ProjectSession.ValidateTimeline(saved).Frames;
                    if (step.Frame >= frames) throw new InvalidDataException($"Step {i + 1} removes its selected frame.");
                }
                texts[file] = saved;
            }
            _checkedUntil = i + 1;
            if (step.Action is StudioFilmAction.Voice or StudioFilmAction.Score or StudioFilmAction.Mix) break;
        }
    }

    public bool Advance(StudioScreen screen)
    {
        if (_capture.Pending) return false;
        if (_settle > 0) { _settle--; return false; }
        if (!screen.InFilmEditor || screen.Project is not IStudioFilmProject { FilmPlan: { } plan } film)
            throw new InvalidOperationException("Expected a valid film in the open Studio editor.");
        Step next = _plan.Steps[_step];
        string name = $"{_step + 1:00}-" + (next.Action?.ToString() ?? "Edit");
        void Snapshot()
        {
            var file = Path.Join(_folder, name + ".png");
            if (!_capture.Request(frame => DuxelFrameCapture.SavePng(file, frame)))
                throw new InvalidOperationException("A Studio capture is already pending.");
        }
        switch (_phase)
        {
            case Phase.Begin:
                if (film.Busy || film.Revision != _expected || screen.ScriptModified ||
                    next.Frame >= plan.Frames)
                    throw new InvalidOperationException("Check the displayed revision, unsaved changes and frame numbers.");
                if (_step >= _checkedUntil) Preflight(film, plan.Frames);
                _started = Environment.TickCount64;
                _oldImage = film.LastFilm?.Image;
                screen.SeekFilm(next.Frame);
                Console.WriteLine($"Studio {name}   frame {next.Frame}   {film.Revision}");
                if (next.Action is { } action)
                {
                    screen.ShowFilm();
                    screen.RunFilm(action);
                    if (!film.Busy) throw new InvalidOperationException(screen.Error ?? "The toolbar command was not started.");
                    _phase = Phase.Wait;
                }
                else
                {
                    screen.EditFilmSource(next.Source!);
                    _phase = Phase.Edit;
                }
                break;
            case Phase.Edit:
                screen.ReplaceFilmText(next.Find!, next.Replace!);
                if (!screen.ScriptModified) throw new InvalidOperationException("The editor stayed clean after an edit.");
                _savedText = AfterSave(next.Source!, screen.FilmEditorText!);
                _phase = Phase.Save;
                break;
            case Phase.Save:
                if (!screen.SaveScript() || screen.ScriptModified || film.Revision == _expected)
                    throw new InvalidOperationException(screen.Error ?? "The editor did not save a new revision.");
                _expected = film.Revision;
                screen.EditFilmSource(next.Source!);
                _phase = Phase.Reopen;
                break;
            case Phase.Reopen:
                if (!screen.EditingCode || screen.ScriptModified || film.Revision != _expected ||
                    _savedText == null || screen.FilmEditorText != _savedText || film.ReadScript(next.Source!).Text != _savedText)
                    throw new InvalidOperationException("The editor did not reopen the saved text.");
                _savedText = null;
                _phase = Phase.Capture;
                break;
            case Phase.Wait:
                if (film.Busy) return false;
                if (next.Action is StudioFilmAction.Preview or StudioFilmAction.Shot or StudioFilmAction.Movie)
                {
                    if (film.LastFilm is not { } last || last.Image == _oldImage || last.Revision != film.Revision ||
                        last.Frame != next.Frame || !File.Exists(last.Image) || !screen.HasFilmPoster ||
                        next.Action != StudioFilmAction.Preview && (!File.Exists(last.Movie) || last.UsesProxyPlates))
                        throw new InvalidOperationException("Expected a new Studio poster and matching output.");
                }
                _expected = film.Revision;
                _phase = Phase.Capture;
                break;
            case Phase.Capture:
                Snapshot();
                _phase = Phase.Next;
                break;
            case Phase.Next:
                if (film.Revision != _expected) throw new InvalidOperationException("The project changed during verification.");
                File.WriteAllBytes(Path.Join(_folder, name + ".json"), JsonSerializer.SerializeToUtf8Bytes(new
                {
                    name, film.Revision, next.Frame, next.Source, film.CanExport, film.ExportProblem,
                    elapsedMs = Environment.TickCount64 - _started,
                    output = film.LastFilm is { } result && result.Image != _oldImage && result.Revision == film.Revision ? result : null
                }, Json));
                if (++_step == _plan.Steps.Length) return true;
                _phase = Phase.Begin;
                break;
        }
        _settle = 2;
        return false;
    }
}
