using Duxel.Core;
using Duxel.Game;
using Duxel.Game.Content;

namespace Duxel.GameStudio;

public sealed partial class StudioScreen
{
    private bool? _showFilm;
    private int _filmFrame, _filmScroll;
    private bool _filmFiles;
    private string? _posterPath;
    private int? _posterFrame;
    private UiImageTexture? _poster;
    public bool InFilmEditor => _showFilm == true && ActiveProject is IStudioFilmProject { HasFilm: true };
    public bool HasFilmPoster => _poster != null && InFilmEditor;
    public int FilmFrame => _filmFrame;

    private void ResetFilm()
    {
        _showFilm = null;
        _filmFrame = _filmScroll = 0;
        _filmFiles = false;
    }

    private bool FilmVisible(IStudioFilmProject film)
    {
        if (_showFilm == null)
        {
            _showFilm = !EditingCode && !Editor.Modified;
            _filmFrame = film.LastFilm?.Frame ?? 0;
        }
        return _showFilm.Value;
    }

    public void ShowFilm()
    {
        if (ActiveProject is not IStudioFilmProject { HasFilm: true } || Playing) return;
        if (Editor.Modified) { Report("Save the scene before switching to Film.", true); return; }
        LeaveScript(() => _showFilm = true);
    }

    public void EditFilmSource(string file)
    {
        if (!InFilmEditor || ActiveProject is not IStudioFilmProject film || !film.FilmSources.Contains(file))
            throw new ArgumentException("Select a text file in the open film.", nameof(file));
        LeaveScript(() => OpenScript(film, file));
    }

    public string? FilmEditorText => InFilmEditor && EditingCode ? _source : null;

    /// <summary>Edit one unambiguous match in the selected film source, leaving it unsaved.</summary>
    public void ReplaceFilmText(string find, string replacement)
    {
        if (!InFilmEditor || _code == null || ActiveProject is not IStudioFilmProject { Busy: false } project ||
            !project.FilmSources.Contains(_script) || _sourceRevision != project.Revision)
            throw new InvalidOperationException("Open a current, editable film source first.");
        _code.Value.Value = ApplyFilmEdit(_code.Value.Value, find, replacement, _code.Options.MaxLength);
    }

    /// <summary>Compute the same edit without changing the open project.</summary>
    public static string ApplyFilmEdit(string source, string find, string replacement, int maxLength)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrEmpty(find);
        ArgumentNullException.ThrowIfNull(replacement);
        int at = source.IndexOf(find, StringComparison.Ordinal);
        if (at < 0 || source.LastIndexOf(find, StringComparison.Ordinal) != at || find == replacement)
            throw new ArgumentException("Choose exactly one match and a different replacement.");
        if ((long)source.Length - find.Length + replacement.Length > maxLength)
            throw new InvalidDataException("The edited text exceeds this editor's limit.");
        return string.Concat(source.AsSpan(0, at), replacement, source.AsSpan(at + find.Length));
    }

    public void SeekFilm(int frame)
    {
        if (ActiveProject is not IStudioFilmProject { FilmPlan: { } plan } || !InFilmEditor ||
            (uint)frame >= plan.Frames)
            throw new ArgumentOutOfRangeException(nameof(frame));
        _filmFrame = frame;
    }

    /// <summary>Run a command on the current shot with the same save and busy checks as the toolbar.</summary>
    public void RunFilm(StudioFilmAction action)
    {
        if (!InFilmEditor || ActiveProject is not IStudioFilmProject film)
            throw new InvalidOperationException("Open the film editor first.");
        RunFilm(film, action);
    }

    private void RunFilm(IStudioFilmProject film, StudioFilmAction action)
    {
        if (film.Busy) return;
        if (ScriptModified || Editor.Modified) { Report("Save your changes before running.", true); return; }
        try
        {
            film.StartFilm(action, _filmFrame);
            Report($"Starting {action}…");
        }
        catch (Exception ex) when (Recoverable(ex) || ex is InvalidOperationException) { Report(ex.Message, true); }
    }

    private void DrawFilm(UiRect r, IStudioFilmProject film)
    {
        var plan = film.FilmPlan;
        int frames = plan?.Frames ?? 1, fps = plan?.FrameRate ?? 30;
        _filmFrame = Math.Clamp(_filmFrame, 0, frames - 1);
        float w = r.Width, h = r.Height;
        bool idle = !film.Busy, ready = idle && !ScriptModified && plan != null;
        bool compact = w < 1000;
        if (!_modal)
        {
            bool ctrl = (_ui.GetKeyModifiers() & KeyModifiers.Ctrl) != 0;
            if (ctrl && Key(UiKey.S) && idle) SaveScript();
            if (ctrl && Key(UiKey.O) && idle) AskOpen();
            if (ctrl && Key(UiKey.N) && idle) NewScene();
            if (Key(UiKey.F5) && ready) RunFilm(film, StudioFilmAction.Preview);
            if (!EditingCode && Key(UiKey.LeftArrow)) _filmFrame = Math.Max(0, _filmFrame - 1);
            if (!EditingCode && Key(UiKey.RightArrow)) _filmFrame = Math.Min(frames - 1, _filmFrame + 1);
        }
        if (_ui.IsPresentationPass && _posterPath != film.LastFilm?.Image)
        {
            if (_poster != null) _canvas!.Images.Unload(_posterPath!);
            _poster = null;
            var current = film.LastFilm;
            // Follow incoming MCP previews only when the user has not scrubbed away or started editing.
            if (current != null && current.Revision == film.Revision && !EditingCode &&
                _filmFrame == (_posterFrame ?? 0) && (uint)current.Frame < frames)
                _filmFrame = current.Frame;
            _posterFrame = current?.Frame;
            _posterPath = current?.Image;
            try { if (_posterPath != null) _poster = _canvas!.Images.Load(_posterPath); }
            catch (Exception e) when (Recoverable(e)) { Report(e.Message, true); }
        }

        if (w < 700 || h < 460)
        {
            Label(r, "Enlarge the window to edit films.", Muted, 15, UiItemHorizontalAlign.Center);
            return;
        }
        Box(new(0, 0, w, 57), Panel);
        if (Button(new(12, 11, 76, 34), "Studio", enabled: idle, hint: "Return to the game editor"))
            LeaveScript(() => _showFilm = false);
        Label(new(103, 11, 47, 34), "FILM", Mint, 15);
        Label(new(153, 11, w - 552, 34), Path.GetFileName(Folder), Text, 17);
        if (Button(new(w - 386, 11, 68, 34), "MCP", hint: "Copy a Studio MCP connection"))
            Choose("Connect a local client", ["Edit files only", "Run trusted code and production tools"], i =>
            {
                _ui.SetClipboardText(film.McpConfig(i == 1));
                Report("Connection settings copied.");
            });
        if (Button(new(w - 310, 11, 88, 34), "Preview", enabled: ready, hint: "Preview with trusted C# (F5). Smaller plates are marked Proxy."))
            RunFilm(film, StudioFilmAction.Preview);
        if (Button(new(w - 214, 11, 84, 34), "Clip", enabled: ready && film.CanExport, hint: film.ExportProblem ?? "Render only the selected shot"))
            RunFilm(film, StudioFilmAction.Shot);
        if (film.Busy)
        {
            if (Button(new(w - 122, 11, 108, 34), "Cancel", Icon.Stop, accent: Coral)) film.CancelFilm();
        }
        else if (Button(new(w - 122, 11, 108, 34), "Export", Icon.Play, enabled: ready && film.CanExport,
            primary: true, hint: film.ExportProblem ?? "Render the full MP4, poster and spoken subtitles"))
            RunFilm(film, StudioFilmAction.Movie);

        float left = compact ? 203 : Math.Clamp(w * .21f, 244, 332);
        float bottom = h - (h < 610 ? 114 : 157);
        var rail = new UiRect(0, 59, left, bottom - 59);
        var body = new UiRect(left + 2, 59, w - left - 2, bottom - 59);
        Box(rail, Panel);
        FilmBrowser(film, rail, plan);
        FilmWorkArea(film, body, plan, compact, ready);
        var timeline = new UiRect(0, bottom + 2, w, h - bottom - 35);
        if (plan != null) FilmTimeline(timeline, plan);
        else Label(timeline, film.FilmProblem ?? "Choose film.json in Sources.", Coral);
        Box(new(0, h - 31, w, 31), Panel);
        string? problem = _error ?? film.FilmProblem;
        var status = problem ?? film.FilmProgress ?? _pointerHint ?? _focusHint ?? film.ExportProblem ?? _message;
        Dot(16, h - 15, 3.5f, problem != null ? Coral : film.Busy || film.ExportProblem != null ? Gold : Mint);
        Label(new(27, h - 31, w - 284, 31), status.ReplaceLineEndings(" "), problem != null ? Coral : Muted, 12);
        if (problem != null && Button(new(w - 252, h - 29, 112, 26), "Copy error", quiet: true))
            _ui.SetClipboardText(problem);
        Label(new(w - 140, h - 31, 123, 31), film.Revision[..Math.Min(10,film.Revision.Length)], Dim, 12, UiItemHorizontalAlign.Right);
    }

    private void FilmBrowser(IStudioFilmProject film, UiRect rail, FilmDocument? plan)
    {
        float w = rail.Width, y = rail.Y;
        if (Button(new(9, y + 9, w / 2 - 11, 31), "Shots", selected: !_filmFiles))
        { _filmFiles = false; _filmScroll = 0; }
        if (Button(new(w / 2 + 2, y + 9, w / 2 - 11, 31), "Sources", selected: _filmFiles))
        { _filmFiles = true; _filmScroll = 0; }
        int total = _filmFiles ? film.FilmSources.Length : plan?.Scenes.Length ?? 0;
        float step = _filmFiles ? 35 : 45;
        int shown = Math.Max(1, (int)((rail.Height - 97) / step));
        if (Over(rail)) _filmScroll -= (int)MathF.Round(_ui.GetMouseWheel() * 3);
        _filmScroll = Math.Clamp(_filmScroll, 0, Math.Max(0, total - shown));
        for (int i = _filmScroll; i < Math.Min(total, _filmScroll + shown); ++i)
        {
            var rect = new UiRect(8, y + 48 + (i - _filmScroll) * step, w - 16, step - 3);
            if (_filmFiles)
            {
                string path = film.FilmSources[i];
                var button = Interact(rect, "Edit " + path, !film.Busy, path);
                FrameControl(rect, button, _script == path, !film.Busy, quiet: true);
                Label(new(rect.X + 8, rect.Y, rect.Width - 16, rect.Height), path["Film/Assets/".Length..], _script == path ? Mint : Text, 13);
                if (button.Activated && _script != path) EditFilmSource(path);
                continue;
            }
            var shot = plan!.Scenes[i];
            bool active = shot.Start <= _filmFrame && _filmFrame < shot.End;
            var pick = Interact(rect, $"Go to shot {i+1}: {shot.Name}");
            FrameControl(rect, pick, active, quiet: true);
            Label(new(12, rect.Y, 33, rect.Height), $"{i+1:00}", active ? Mint : Dim, 13, UiItemHorizontalAlign.Center);
            Label(new(50, rect.Y + 2, w - 65, 19), shot.Name, active ? Text : Muted, 14);
            Label(new(50, rect.Y + 20, w - 65, 19), $"{shot.Start} – {shot.End-1}    {(shot.End-shot.Start)/(double)plan.FrameRate:0.0}s", active ? Blue : Dim, 12);
            if (pick.Activated) _filmFrame = shot.Start;
        }
        if (total > shown)
        {
            float size = (rail.Height - 99) / total;
            Box(new(w - 6, y + 48 + _filmScroll * size, 3, shown * size), Edge, 1);
        }
        if (Button(new(10, y + rail.Height - 41, w - 20, 31), "Edit timeline", enabled: !film.Busy,
            hint: "Open Film/Assets/film.json in the built-in editor")) EditFilmSource("Film/Assets/film.json");
    }

    private void FilmWorkArea(IStudioFilmProject film, UiRect body, FilmDocument? plan, bool compact, bool ready)
    {
        float x = body.X, y = body.Y, w = body.Width;
        var shot = plan?.Scenes.LastOrDefault(s => s.Start <= _filmFrame && _filmFrame < s.End);
        Box(new(x,y,w,46), Surface);
        float unit = Math.Min(108,(w-18)/6);
        bool sound = film.CanPrepareSound && ready;
        bool bake = film.CanBake && ready;
        string missing = "Configure DUXEL_FILM_PROVIDER to use local sound tools";
        void ActionButton(int index, string name, StudioFilmAction action, bool enabled, string hint)
        {
            if (Button(new(x+9+unit*index,y+7,unit-5,31), name, enabled: enabled, hint: hint)) RunFilm(film, action);
        }
        ActionButton(0, "Voice", StudioFilmAction.Voice, sound, film.CanPrepareSound ? "Prepare narration, caption cuts and shot timing" : missing);
        ActionButton(1, "Score", StudioFilmAction.Score, sound, film.CanPrepareSound ? "Request an instrumental from the local provider" : missing);
        ActionButton(2, "Mix", StudioFilmAction.Mix, sound, film.CanPrepareSound ? "Build the sound regions and gain curves" : missing);
        ActionButton(3, "Bake", StudioFilmAction.Bake, bake && (shot?.Plate != null || shot?.Blender != null), "Run this shot's trusted Blender source");
        ActionButton(4, "Bake all", StudioFilmAction.BakeAll, bake && plan?.Scenes.Any(s => s.Plate != null || s.Blender != null) == true,
            "Rebuild plates and linked Blender models. Results are saved after each bake.");
        if (Button(new(x+9+unit*5,y+7,unit-5,31), "Script", enabled: !film.Busy, hint: "Open dialogue.txt or the film script"))
            EditFilmSource(film.FilmSources.Contains("Film/Assets/dialogue.txt") ? "Film/Assets/dialogue.txt" : "Film/Scripts/Production.cs");
        if (w > 810) Label(new(x+unit*6+14,y+7,w-unit*6-29,31), plan == null ? "" :
            $"{plan.Width} × {plan.Height}    {plan.FrameRate} fps", Muted, 13, UiItemHorizontalAlign.Right);

        var panel = new UiRect(x,y+48,w,body.Height-48);
        bool sideBySide = EditingCode && !compact;
        if (!EditingCode || sideBySide)
        {
            var preview = panel with { Width = sideBySide ? Math.Clamp(w*.36f,275,452) : w };
            FilmPoster(film, preview, shot?.Name ?? "");
            panel = panel with { X = preview.X+preview.Width+2, Width = w-preview.Width-2 };
        }
        if (!EditingCode) return;
        float right = panel.X+panel.Width;
        bool stale = _sourceRevision != film.Revision;
        Box(new(panel.X,panel.Y,panel.Width,43),Panel);
        Label(new(panel.X+12,panel.Y,panel.Width-244,43),Path.GetFileName(_script)+(ScriptModified?"  *":"")+
            (stale?"   /   Changed on disk":""),stale?Gold:Text,13);
        if (Button(new(right-227,panel.Y+6,70,30),"Reload",enabled: !film.Busy))
        {
            string file = _script;
            EditFilmSource(file);
        }
        if (Button(new(right-152,panel.Y+6,68,30),"Save",enabled:!film.Busy && ScriptModified,primary:true)) SaveScript();
        if (Button(new(right-79,panel.Y+6,71,30),"Close")) LeaveScript(() => { });
        if (EditingCode) ScriptArea(new(panel.X,panel.Y+45,panel.Width,panel.Height-45));
    }

    private void FilmPoster(IStudioFilmProject film, UiRect r, string name)
    {
        if (_poster == null || film.LastFilm is not { } output)
        {
            float mid = r.Y + r.Height / 2;
            Label(new(r.X,mid-51,r.Width,36), name, Text, 21, UiItemHorizontalAlign.Center);
            Label(new(r.X,mid-9,r.Width,24), "Choose Preview to render the selected frame.", Muted, 14, UiItemHorizontalAlign.Center);
            Label(new(r.X,mid+23,r.Width,24), "Only run projects and tools you trust.", Gold, 13, UiItemHorizontalAlign.Center);
            return;
        }
        bool stale = output.Revision != film.Revision || ScriptModified || output.Frame != _filmFrame;
        string kind = output.UsesProxyPlates ? (stale ? "Previous proxy" : "Proxy preview") : stale ? "Previous preview" : name;
        Label(new(r.X+9,r.Y+2,r.Width-18,32), kind + $"    /    Frame {output.Frame}",
            stale || output.UsesProxyPlates ? Gold : Mint, 13, UiItemHorizontalAlign.Center);
        if (output.Movie != null && Button(new(r.X+r.Width/2-93,r.Y+r.Height-36,186,30), "Copy movie path",
            hint: output.Movie)) { _ui.SetClipboardText(output.Movie); Report("Movie path copied."); }
        if (!_ui.IsPresentationPass) return;
        float scale = Math.Min((r.Width-16)/_poster.Width,(r.Height-78)/_poster.Height);
        if (scale <= 0) return;
        float w = MathF.Floor(_poster.Width*scale), h = MathF.Floor(_poster.Height*scale);
        float x = MathF.Round(r.X+(r.Width-w)/2), y = MathF.Round(r.Y+(r.Height-h)/2);
        _draw.AddImage(_poster.TextureId, new(x,y),new(x+w,y+h),new(0,0),new(1,1),StudioCanvas.White);
    }

    private void FilmTimeline(UiRect r, FilmDocument plan)
    {
        Box(r,Panel);
        float x = r.X+121, w = r.Width-142, y = r.Y+38;
        bool roomy = r.Height > 90;
        float height = roomy ? 34 : 20;
        Label(new(14,r.Y+3,180,31),$"{_filmFrame} / {plan.Frames-1}    ·    {_filmFrame/(double)plan.FrameRate:0.00}s",Mint,14);
        if (Button(new(r.Width-109,r.Y+4,94,28),"Go to…",quiet:true))
            Prompt("Go to frame", $"0 to {plan.Frames-1}", _filmFrame.ToString(), s =>
            {
                if (!int.TryParse(s,out int frame) || (uint)frame >= plan.Frames)
                    throw new InvalidDataException("Choose a frame in the timeline.");
                SeekFilm(frame);
            });
        var cue = plan.Captions.FirstOrDefault(c => c.Start<=_filmFrame && c.End>_filmFrame);
        Label(new(200,r.Y+3,r.Width-320,31),cue?.Text.ReplaceLineEndings("  ") ?? "",Text,14,UiItemHorizontalAlign.Center);
        Label(new(16,y,96,height),"Picture",Muted,13);
        var seek = new UiRect(x,y,w,r.Height-42);
        if (Hot(seek) && _down)
            _filmFrame = Math.Clamp((int)((_mouse.X-x)/w*plan.Frames),0,plan.Frames-1);
        float Pos(int n) => x+w*n/plan.Frames;
        foreach (var shot in plan.Scenes)
        {
            bool here = shot.Start <= _filmFrame && _filmFrame < shot.End;
            float a = Pos(shot.Start), span = Math.Max(1, Pos(shot.End)-a-2);
            Box(new(a,y,span,height), here ? Checked : Control, 3);
            if (span >= 54) Label(new(a+4,y,span-8,height),shot.Name,here?Text:Muted,12,UiItemHorizontalAlign.Center);
        }
        y += height+5;
        Label(new(16,y,96,16),"Captions",Muted,12);
        foreach (var c in plan.Captions)
            Box(new(Pos(c.Start),y,Math.Max(1,Pos(c.End)-Pos(c.Start)-2),roomy?15:8),Blue,2);
        if (roomy)
        {
            y+=20;
            Label(new(16,y,96,16),"Sound",Muted,12);
            double samples = (double)plan.Frames * 48000 / plan.FrameRate;
            foreach (var clip in plan.Audio)
            {
                if (clip == null || clip.Start < 0 || clip.Start >= samples) continue;
                float start = (float)(clip.Start/samples), duration = Math.Min(1-start,(float)((clip.Length??(long)samples)/samples));
                if (duration <= 0) continue;
                int lane = clip.Bus == FilmBus.Music ? 1 : clip.Bus == FilmBus.Narration ? 0 : 2;
                Box(new(x+w*start,y+lane*5,Math.Max(1,w*duration),4),lane==0?Mint:lane==1?Gold:Coral,1);
            }
        }
        float px = Pos(_filmFrame);
        Line(px,seek.Y-3,px,r.Y+r.Height-4,Text,2);
        Dot(px,seek.Y-2,3,Text);
    }
}
