using Duxel.App;
using Duxel.Core;
using Duxel.Game.Content;

namespace Duxel.Game;

/// <summary>Root C# script for a Studio game. One instance per play session.
/// A project owns its rules, cameras, UI, and any additional worlds.</summary>
public abstract partial class GameScript : IGameSimulation, IDisposable
{
    private GameScene? _scene;

    public SceneDocument Document { get; private set; } = null!;
    public GameScene Scene => _scene ?? throw new InvalidOperationException("The game is not running.");
    public GameDisplay Display { get; } = new();
    /// <summary>Optional version and update channel compiled into the player by Studio.</summary>
    public GameRelease? ReleaseInfo { get; internal set; }
    public virtual string WindowTitle => ReleaseInfo == null ? Document.Name : $"{Document.Name} v{ReleaseInfo.Version}";
    internal bool HasGameIcon { get; set; }
    internal Action? Ready { get; set; }
    internal Action? FlushSaves { get; set; }

    internal DuxelAppOptions WindowOptions(UiScreen screen, string title, int width = 1280, int height = 720)
    {
        var options = GameWindow.Options(screen, title, width, height);
#if DUXEL_SURFACE_UNAVAILABLE
        if (screen is LiveScreen live)
            options = options with { Frame = options.Frame with { SurfaceUnavailable = live.Suspend } };
#endif
        return Display.Bind(options with { Window = options.Window with {
            IconPath = HasGameIcon ? Path.Combine(AssetDirectory, "game.ico") : null, RelativePointer = Input.RightDrag } });
    }

    public GameInputMap Input { get; } = new();
    public string SaveDirectory { get; private set; } = null!;
    public string AssetDirectory => Path.Combine(AppContext.BaseDirectory, "Assets");
    public UiRect Viewport { get; internal set; } = new(0, 0, 1280, 720);
    public virtual int TickRate => 60;

    /// <summary>Return false when a live scene can wait for input, an explicit wake or a deadline.
    /// In Draw, call ui.RequestFrameAt(ui.GetTime() + delay) for the next timed update.</summary>
    public virtual bool ContinuousRendering => true;

    /// <summary>Set up bindings and initial state before the first simulation tick.</summary>
    public virtual void Start() { }

    /// <summary>Read device input during each live input pass. Override for game-specific controls.
    /// Keep rules in Update or Command so the same actions can be tested without a window.</summary>
    public virtual GameInput ReadInput(UiImmediateContext ui, GamepadState gamepad) => Input.Read(ui, Viewport, gamepad);

    /// <summary>Called after the scene's behaviors on every fixed tick. Return false to finish.</summary>
    public virtual bool Update(GameTick tick, GameInput input) => true;

    /// <summary>Draw in the current window. Put gameplay state changes in Update for repeatable tests.</summary>
    public abstract void Draw(UiImmediateContext ui, UiRect viewport);

    /// <summary>Handle a game-specific action, e.g. a turn or dialogue choice. Test steps call this
    /// once before the first tick. Live controls can dispatch to the same method.</summary>
    public virtual void Command(string command) =>
        throw new ArgumentException($"This game does not handle command '{command}'.", nameof(command));

    /// <summary>Optional numeric game state visible to automated play tests.</summary>
    public virtual void Observe(IDictionary<string, double> state) { }

    /// <summary>Release script-owned resources while the scene is still available.</summary>
    public virtual void Stop() { }

    public GameSession Open(SceneDocument document, IReadOnlyDictionary<string, Func<SceneNode, GameBehavior>> bindings,
        string saveDirectory)
    {
        if (Document != null) throw new InvalidOperationException("Create a fresh script for each session.");
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(bindings);
        SaveDirectory = Path.GetFullPath(saveDirectory);
        _scene = document.Instantiate(bindings);
        Document = document;
        try
        {
            Start();
            return new(this, TickRate);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    bool IGameSimulation.Update(GameTick tick, GameInput input)
    {
        Scene.Update(tick, input);
        bool running = Update(tick, input);
#if DUXEL_PLAYER_VERIFICATION && !DUXEL_BROWSER
        GameEffects.AdvanceAudio(tick);
#endif
        // A host with asynchronous storage must see the save before presenting this tick.
        if (input.WasPressed(GameButtons.Save)) FlushSaves?.Invoke();
        return running;
    }

    public void Dispose()
    {
        if (_scene == null) return;
        try { Stop(); }
        finally
        {
            var scene = _scene;
            _scene = null;
            scene.Dispose();
        }
    }

    /// <summary>Create a host-independent, fixed-step game screen. The caller owns the session and the input device.</summary>
    public UiScreen CreateScreen(GameSession session, Action requestFrame, Action finished, Func<GamepadState>? readGamepad = null)
    {
        ArgumentNullException.ThrowIfNull(requestFrame);
        ArgumentNullException.ThrowIfNull(finished);
        ValidateSession(session);
        return new LiveScreen(this, session, requestFrame, finished, readGamepad);
    }

    private void ValidateSession(GameSession session)
    {
        if (_scene == null || !ReferenceEquals(session.Simulation, this))
            throw new InvalidOperationException("Open a session on this script before showing the game.");
    }

    /// <summary>Run the live game or present a frozen play-test result to the renderer for capture.</summary>
    public void Show(GameSession session, string? capturePath = null)
    {
        ValidateSession(session);
        if (capturePath == null)
        {
            using var pad = new GamepadDevice();
            var live = CreateScreen(session, DuxelApp.RequestFrame, DuxelApp.Exit, pad.Poll);
            DuxelApp.Run(WindowOptions(live, WindowTitle));
            return;
        }

        var screen = new CaptureScreen(this, capturePath);
        var options = WindowOptions(screen, WindowTitle);
        DuxelApp.Run(options with { Frame = options.Frame with { Capture = screen.Capture } });
        if (!screen.Saved) throw new IOException("The game closed before capturing a frame.");
    }

    private bool SetViewport(UiImmediateContext ui)
    {
        var size = ui.GetMainViewport().Size;
        if (size.X <= 0 || size.Y <= 0) return false;
        Viewport = new(0, 0, size.X, size.Y);
        return true;
    }

    private void Present(UiImmediateContext ui)
    {
        Display.Apply(ui);
        Draw(ui, Viewport);
        if (Ready is { } ready) { Ready = null; ready(); }
    }

    private sealed class LiveScreen(GameScript game, GameSession session, Action requestFrame, Action finished,
        Func<GamepadState>? readGamepad) : UiScreen
    {
        private double? _previous;
        private bool _finished;

        // Restart the wall-clock interval on the first visible frame. Keep the simulation's partial tick.
        internal void Suspend() => _previous = null;

        public override void Render(UiImmediateContext ui)
        {
            if (_finished || !game.SetViewport(ui)) return;
            game.Input.Touch.Resize(game.Viewport);
            var input = game.ReadInput(ui, readGamepad?.Invoke() ?? default);
            if (!ui.IsPresentationPass) return;
            double now = ui.GetTime();
            session.Advance(Math.Clamp(now - (_previous ?? now), 0, .25), input);
            _previous = now;
            game.Present(ui);
            game.Input.Touch.Draw(ui);
            if (session.Finished)
            {
                _finished = true;
                finished();
            }
            else if (game.ContinuousRendering) requestFrame();
        }
    }

    private sealed class CaptureScreen(GameScript game, string capturePath) : UiScreen
    {
        private int _frames;
        public DuxelFrameCapture Capture { get; } = new();
        public bool Saved { get; private set; }

        public override void Render(UiImmediateContext ui)
        {
            if (!game.SetViewport(ui) || !ui.IsPresentationPass) return;
            game.Present(ui);
            if (++_frames == 5 && !Capture.Request(image =>
            {
                DuxelFrameCapture.SavePng(capturePath, image);
                Saved = true;
            })) throw new InvalidOperationException("Frame capture is busy.");
            if (Saved && !Capture.Pending) DuxelApp.Exit();
            else DuxelApp.RequestFrame();
        }
    }
}
