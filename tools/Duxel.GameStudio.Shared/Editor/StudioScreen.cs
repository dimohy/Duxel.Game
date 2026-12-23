using System.Diagnostics;
using System.Numerics;
using Duxel.Core;
using Duxel.Game;
using Duxel.Game.Content;

namespace Duxel.GameStudio;

public sealed partial class StudioScreen : UiScreen, IDisposable
{
    private readonly GameInputMap _input = new();
    private StudioSound? _sound;
    private bool _muted;
    private bool _soundReported;
    private readonly bool _playerOnly;
    private StudioGame? _preview;
    private SceneDocument? _loaded;
    private string? _loadedFolder;
    private string? _loadError;
    private bool _reloadAssets;
    private volatile bool _unsaved;
    private int _closePending;
    private GameSession? _session;
    private StudioCanvas? _canvas;
    private double? _previous;
    private float _time;
    private bool _animate, _maximize;
    private string? _error;
    private string _message = "Ready";
    private UiImmediateContext _ui = null!;
    private UiDrawListBuilder _draw = null!;
    private UiVector2 _mouse;
    private bool _click, _down, _modal;
    private readonly string _workspace;
    private double _elapsed;
    private SceneEditor? _playEffects;
    private SceneEditor EffectsEditor => _playEffects ?? Editor;
    private SceneEditor? CurrentHistory => EditingCode ? null : !Playing ? Editor : ShowEffects ? _playEffects : null;
    public bool ShowEffects { get; set; }
    private readonly List<string> _log = new();
    public SceneEditor Editor { get; private set; }
    public bool Playing => _session != null;
    public bool Paused => _session?.Clock.Paused == true;
    public bool Expanded => _playerOnly || _maximize;
    public StudioGame? Game => _session?.Simulation as StudioGame ?? _preview;
    public long Ticks => _session?.Clock.Ticks ?? 0;
    public UiRect Viewport { get; private set; }
    public string? Error => _error;
    public UiRendererFrameMetrics Metrics { get; private set; }
    public int PresentedFrames { get; private set; }
    public string Folder => Editor.FilePath == null ? _workspace : Path.GetDirectoryName(Editor.FilePath)!;
    public Action<StudioScreen>? AfterFrame { get; init; }
    public Action? ClosePlayer { get; init; }
    public Func<GamepadState>? ReadGamepad { get; init; }
    public bool AudioEnabled { get; }
    /// <summary>Drive scripted captures at 60 Hz without borrowing live keyboard or pointer input.</summary>
    public bool ScriptedCapture { get; init; }
    public bool GamepadConnected { get; private set; }

    public StudioScreen(SceneEditor? editor = null, string? workspace = null, bool playerOnly = false, bool audioEnabled = false)
    {
        Editor = editor ?? new(StudioScenes.New("Grove"));
        _unsaved = Editor.Modified || ScriptModified;
        _workspace = Path.GetFullPath(workspace ?? Environment.CurrentDirectory);
        _playerOnly = playerOnly;
        AudioEnabled = audioEnabled;
        if (playerOnly) Play();
    }

    public void Play()
    {
        EndDrag();
        if (_loadError != null && ReferenceEquals(_loaded, Editor.Document) && Folder == _loadedFolder)
            throw new InvalidDataException(_loadError);
        var live = StudioGame.Create(Editor.Document);
        try { live.ValidatePlay(); }
        catch { live.Dispose(); throw; }
        Stop();
        _soundReported = false;
        _sound ??= new StudioSound(AudioEnabled);
        _sound.Mixer.MasterGain = _muted ? 0 : 1;
        try { _sound.Start(live, Folder); }
        catch { live.Dispose(); throw; }
        _session = new(live);
        if (!_playerOnly) _playEffects = new(live.Document);
        _input.Reset();
        _previous = null;
        _animate = false;
        Report("Playing a copy of " + Editor.Document.Name);
    }

    public void Pause()
    {
        if (_session == null || _session.Finished) return;
        _session.Clock.Paused = !Paused;
        _sound!.Mixer.Paused = Paused;
        _previous = null;
        Report(Paused ? "Paused" : "Resumed");
    }

    public void Stop()
    {
        EndDrag();
        _playEffects = null;
        _sound?.Stop();
        _session?.Dispose();
        _session = null;
        _previous = null;
        _input.Reset();
        _animate = false;
        Report("Edit mode");
    }

    public void Open(SceneEditor editor)
    {
        Stop();
        CloseScript();
        ResetFilm();
        Editor = editor;
        _unsaved = editor.Modified;
        _collapsed.Clear();
        _listed = null;
        _loadError = null;
        _reloadAssets = true;
        _preview?.Dispose();
        _preview = null;
        _loaded = null;
        _time = 0;
        _listStart = 0;
        ShowEffects = ExpandedProfile = ShowConsole = false;
        _panelScroll = _effectsScroll = 0;
        _profiler.Reset();
        _filter = "";
        ResetCamera();
        Report("Opened " + editor.Document.Name);
    }

    // The platform thread only signals the UI. Document access, dialogs and
    // file writes stay on the same thread as the rest of the editor.
    public bool CanClose()
    {
        if (_playerOnly || !_unsaved) return true;
        Interlocked.Exchange(ref _closePending, 1);
        return false;
    }

    private void Report(string message, bool error = false)
    {
        _message = message;
        _error = error ? message : null;
        if (_log.Count == 80) _log.RemoveAt(0);
        _log.Add((error ? "!  " : "   ") + message);
    }

    private void Refresh()
    {
        var doc = Editor.Document;
        if (!_reloadAssets && _loaded != null && _loadedFolder == Folder && _preview != null && _preview.TryApplyEffects(doc))
            _loaded = doc;
        if (!ReferenceEquals(_loaded, doc) || _loadedFolder != Folder)
        {
            _loaded = _ui.IsPresentationPass ? doc : null;
            _loadedFolder = Folder;
            _preview?.Dispose();
            _preview = null;
            try
            {
                _preview = ActiveProject == null ? StudioGame.Create(doc) : new LayoutGame(doc);
                if (_ui.IsPresentationPass)
                {
                    if (_reloadAssets) _canvas!.UnloadFiles();
                    _reloadAssets = false;
                    _canvas!.LoadImages(doc, Folder);
                }
                _loadError = null;
                _error = null;
            }
            catch (Exception e) when (Recoverable(e))
            {
                _preview?.Dispose();
                _preview = null;
                if (Playing) Stop();
                _loadError = e.Message;
                Report(_loadError, true);
            }
        }
        if (!Playing) _preview?.Scrub(_time);
    }

    private static bool Recoverable(Exception e) => e is IOException or InvalidDataException or
        UnauthorizedAccessException or ArgumentException or FormatException or NotSupportedException or OverflowException;

    public override void Render(UiImmediateContext ui)
    {
        // Ordered batches can contain both sides of a click. Process every event,
        // but advance the simulation and upload textures only on presentation.
        if (_canvas == null && !ui.IsPresentationPass) return;
        long start = Stopwatch.GetTimestamp();
        long allocated = ui.IsPresentationPass && !_playerOnly ? GC.GetAllocatedBytesForCurrentThread() : 0;
        _ui = ui;
        _draw = ui.GetWindowDrawList();
        _canvas ??= new(ui);
        _mouse = ui.GetMousePos();
        _pointerHint = _focusHint = null;
        if (Interlocked.Exchange(ref _closePending, 0) != 0 && _dialog == null)
        {
            EndDrag();
            if (Playing && !Paused) Pause();
            DiscardOr(() => ClosePlayer?.Invoke(), closing: true);
        }
        _modal = _dialog != null || ScriptedCapture;
        _click = !_modal && ui.IsMouseClicked(0);
        _down = !_modal && ui.IsMouseDown(0);
        Metrics = ui.GetRendererFrameMetrics();
        if (!_playerOnly && ui.IsPresentationPass) _profiler.Observe(ui);
        if (!_soundReported && _sound?.Fault is { } fault)
        {
            Report("Audio device: " + fault.Message, true);
            _soundReported = true;
        }
        var now = ui.GetTime();
        _elapsed = !ui.IsPresentationPass ? 0 : ScriptedCapture ? 1d / 60 : Math.Clamp(now - (_previous ?? now), 0, .25);
        if (ui.IsPresentationPass) _previous = now;
        var size = ui.GetMainViewport().Size;
        var screen = new UiRect(0, 0, size.X, size.Y);
        Box(screen, Base);
        PollProject();
        if (!_playerOnly && !Playing && ActiveProject is IStudioFilmProject { HasFilm: true } film &&
            FilmVisible(film))
        {
            DrawFilm(screen, film);
            if (_dialog != null) Dialog(screen);
            TrackDialog();
            _unsaved = Editor.Modified || ScriptModified;
            if (!ui.IsPresentationPass) return;
            PresentedFrames++;
            if (_click || _down || _dialogFrame) ui.RequestFrameAt(now + 1d / 60);
            _dialogFrame = false;
            AfterFrame?.Invoke(this);
            return;
        }
        Refresh();
        if (!_modal) Keys();
        bool narrow = size.X < 920 || size.Y < 595;
        bool focus = Expanded || narrow;
        float head = _playerOnly ? 0 : 56;
        float left = focus ? 0 : Math.Clamp(MathF.Round(size.X * .177f), 196, 274);
        float right = focus ? 0 : Math.Clamp(MathF.Round(size.X * .215f), 245, 330);
        float foot = _playerOnly ? 0 : 29;
        float bottom = size.Y - foot;
        float timeline = focus || EditingCode ? 0 : Math.Clamp(MathF.Round(size.Y * .17f), 112, 160);
        float width = Math.Max(0, size.X - left - right);
        if (!_playerOnly) Header(size.X, narrow);
        if (!focus)
        {
            Hierarchy(new(0, head, left, bottom - head));
            bool modal = _modal;
            _modal |= EditingCode;
            Inspector(new(size.X - right, head, right, bottom - head));
            if (timeline > 0) Timeline(new(left, bottom - timeline, width, timeline));
            _modal = modal;
        }
        var area = new UiRect(left, head, width, Math.Max(0, bottom - head - timeline));
        if (!_playerOnly && area.Height >= 40)
        {
            if (ActiveProject is { } project) ProjectBar(new(area.X, area.Y, area.Width, 40), project);
            else Toolbar(new(area.X, area.Y, area.Width, 40));
            area = area with { Y = area.Y + 40, Height = area.Height - 40 };
        }
        Viewport = area;
        if (area.Width >= 2 && area.Height >= 2)
        {
            _draw.PushClipRect(area);
            try
            {
                if (EditingCode) ScriptArea(area);
                else if (!_showLayout && ActiveProject is { } active) ProjectFrame(area, active);
                else Scene(area);
            }
            finally { _draw.PopClipRect(); }
        }
        if (!_playerOnly)
        {
            Box(new(0, bottom, size.X, foot), Panel);
            Dot(16, bottom + 15, 3.5f, _error == null ? Mint : Coral);
            string? hint = _pointerHint ?? _focusHint;
            float statusWidth = size.X < 500 ? size.X - 40 : size.X * .59f - 29;
            Label(new(29, bottom, statusWidth, foot), _error ?? hint ?? _message,
                _error != null ? Coral : hint != null ? Text : Muted, 12);
            var info = EditingCode ? $"Ln {_code!.Line}    Col {_code.Column}      Ctrl+S   Save script" : ActiveProject != null ? "F5   Run C#      Ctrl+S   Save      F11   Focus" : narrow ? "Enlarge window for panels" :
                Playing ? "P   Pause       R   Restart       Esc   Stop" : Game is WindpostGame ?
                "Right drag   Orbit      Shift + right drag   Pan      F   Focus" : "Wheel   Zoom       Right drag   Pan       F5   Play       F11   Focus";
            if (size.X >= 500) Label(new(size.X * .6f, bottom, size.X * .4f - 16, foot), info, Muted, 12, UiItemHorizontalAlign.Right);
        }
        if (_dialog != null) Dialog(screen);
        TrackDialog();
        _unsaved = Editor.Modified || ScriptModified;
        if (!ui.IsPresentationPass) return;
        if (!_playerOnly)
            _profiler.Submit(ui.GetDrawDataFrameId(), Stopwatch.GetElapsedTime(start).TotalMilliseconds,
                GC.GetAllocatedBytesForCurrentThread() - allocated, Game?.VisibleCount ?? 0, Ticks);
        PresentedFrames++;
        if ((Playing && !Paused && !_session!.Finished) || _animate || _down || _ui.IsMouseDown(1))
            ui.RequestFrameAt(now + 1d / 120);
        else if (Playing && ReadGamepad != null) ui.RequestFrameAt(now + 1d / 30);
        if (_click || _ui.IsMouseReleased(0) || _ui.GetMouseWheel() != 0 || _dialogFrame || !ReferenceEquals(_loaded, Editor.Document))
            ui.RequestFrameAt(now + 1d / 60);
        _dialogFrame = false;
        AfterFrame?.Invoke(this);
    }

    private void Keys()
    {
        var mods = _ui.GetKeyModifiers();
        bool ctrl = (mods & KeyModifiers.Ctrl) != 0;
        bool shift = (mods & KeyModifiers.Shift) != 0;
        if (Key(UiKey.F11)) _maximize = !_maximize;
        if (EditingCode)
        {
            if (ctrl && Key(UiKey.S)) SaveScript();
            else if (ctrl && Key(UiKey.O)) AskOpen();
            else if (ctrl && Key(UiKey.N)) NewScene();
            else if (Key(UiKey.F5)) TryPlay();
            return;
        }
        if (Key(UiKey.M)) ToggleSound();
        if (Key(UiKey.Escape))
        {
            if (_playerOnly) { ClosePlayer?.Invoke(); return; }
            if (EffectsEditor.InGesture) EndDrag(true);
            else if (Playing) Stop();
            else if (_maximize) _maximize = false;
            else Editor.Select(-1);
            return;
        }
        if (ctrl && CurrentHistory is { } history && (Key(UiKey.Z) || Key(UiKey.Y)))
        {
            EndDrag();
            if (shift || Key(UiKey.Y)) history.Redo(); else history.Undo();
            return;
        }
        if (Playing)
        {
            if (Key(UiKey.F5) && !_playerOnly) Stop();
            else if (Key(UiKey.P)) Pause();
            else if (Key(UiKey.R)) TryPlay();
            return;
        }
        if (Key(UiKey.F5)) { TryPlay(); return; }
        if (ctrl)
        {
            if (Key(UiKey.S)) Save(shift);
            else if (Key(UiKey.O)) AskOpen();
            else if (Key(UiKey.N)) NewScene();
            else if (Key(UiKey.D)) Duplicate();
            else if (Key(UiKey.F)) Filter();
            return;
        }
        if (Key(UiKey.Delete)) Editor.Delete();
        if (Key(UiKey.F2) && Editor.Selected != null) Rename();
        if (Key(UiKey.F)) FrameSelection();
        if (Key(UiKey.W)) _tool = Tool.Move;
        if (Key(UiKey.E)) _tool = Tool.Rotate;
        if (Key(UiKey.R)) _tool = Tool.Scale;
        if (Key(UiKey.K)) ToggleKey();
        if (!Editor.InGesture && Editor.Selected is { } node)
        {
            int Axis(UiKey a, UiKey b) => (_ui.IsKeyPressed(a) ? 1 : 0) - (_ui.IsKeyPressed(b) ? 1 : 0);
            var move = new Vector3(Axis(UiKey.RightArrow, UiKey.LeftArrow), Axis(UiKey.DownArrow, UiKey.UpArrow), 0);
            if (move != Vector3.Zero)
            {
                var pose = node.Sample(_time);
                if (Game is WindpostGame) move = new Vector3(move.X, 0, move.Y) * .1f;
                ChangePose(pose with { Position = pose.Position + move * (shift ? 10 : 1) });
            }
        }
    }

    private void TryPlay()
    {
        if (ActiveProject != null) { ProjectAction(StudioProjectAction.Play); return; }
        try { Play(); }
        catch (Exception e) when (Recoverable(e)) { Report(e.Message, true); }
    }

    private bool Key(UiKey key) => _ui.IsKeyPressed(key, false);

    private void ToggleSound()
    {
        _muted = !_muted;
        if (_sound != null) _sound.Mixer.MasterGain = _muted ? 0 : 1;
        Report(_muted ? "Muted" : "Sound on");
    }

    public void Dispose()
    {
        CloseScript();
        _project?.Dispose();
        _session?.Dispose();
        _preview?.Dispose();
        _sound?.Dispose();
        // Disposing the host destroys any remaining GPU textures. Explicit reloads
        // release the old resources while the UI context is still presenting.
    }
}
