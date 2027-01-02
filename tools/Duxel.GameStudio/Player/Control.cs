using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Duxel.App;
using Duxel.Core;
using Duxel.Game;

namespace StudioPlayer;

/// <summary>One local player, one command at a time. Only the simulation thread touches the game.</summary>
internal sealed class Control(GameScript game, GameSession session, string directory, string revision) : UiScreen
{
    private readonly StreamReader _input = new(Console.OpenStandardInput(), Encoding.UTF8);
    private readonly StreamWriter _output = new(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
    private readonly DuxelFrameCapture _capture = new();
    private readonly UiRendererFrameMetrics[] _frames = new UiRendererFrameMetrics[32];
    private readonly Queue<double> _intervals = new();
    private UiRendererFrameMetrics _lastFrame;
    private int _presented, _warmup;
    private Task<string?> _read = null!;
    private PlayResponse? _pending;
    private Task<UiImageData>? _shot;
    private bool _running, _graphics, _liveInput, _suspended;
#if !DUXEL_SURFACE_UNAVAILABLE
    private nint _legacyWindow;
#endif
    private GameButtons _held;
    private long _previous;
    private double _updateMs;

    public void Run(bool graphics)
    {
        _graphics = graphics;
        ReadNext();
        if (graphics)
        {
            var options = game.WindowOptions(this, game.WindowTitle + "  /  Studio");
            var window = options.Window;
#if DUXEL_SURFACE_UNAVAILABLE
            var frame = options.Frame with { Capture = _capture, SurfaceUnavailable = OnSuspended };
#else
            var frame = options.Frame with { Capture = _capture };
            // Older packages only notify the screen on the transition to hidden.
            if (OperatingSystem.IsWindows())
                window = window with { WindowCreated = handle =>
                {
                    _legacyWindow = handle;
                    options.Window.WindowCreated?.Invoke(handle);
                } };
#endif
            DuxelApp.Run(options with
            {
                Window = window,
                Renderer = options.Renderer with { CollectFrameMetrics = true },
                Frame = frame
            });
        }
        else
        {
            while (true)
            {
                _read.Wait(_running ? Math.Max(1, 500 / session.Clock.Rate) : Timeout.Infinite);
                if (!Pump(false)) break;
            }
        }
    }

    private bool Pump(bool graphics, GameInput liveInput = default)
    {
        if (_running && !_suspended)
        {
            long now = Stopwatch.GetTimestamp();
            session.Advance(Math.Min(.25, Stopwatch.GetElapsedTime(_previous, now).TotalSeconds), _liveInput ? liveInput : game.Input.Sample(_held));
            _previous = now;
            if (session.Finished) _running = false;
        }
        if (!_read.IsCompleted) return true;
        var line = _read.GetAwaiter().GetResult();
        if (line == null) return false;
        var request = JsonSerializer.Deserialize(line, Protocol.Default.PlayRequest)
            ?? throw new InvalidDataException("Missing play command.");
        GamePlayResult? batch = null;
        _updateMs = 0;
        if (_suspended && request.Capture)
        {
            _pending = State(null) with { CaptureUnavailable = true };
            Reply();
            return true;
        }
        switch (request.Action)
        {
            case "stop": return false;
            case "live" when graphics && !session.Finished:
            case "resume" when !session.Finished:
                _liveInput = request.Action == "live";
                _previous = Stopwatch.GetTimestamp();
                _running = true;
                _held = request.Held;
                break;
            case "input" when _running && !_liveInput: _held = request.Held; break;
            case "pause": _running = _liveInput = false; break;
            case "inspect": break;
            case "step" when !_running && request.Steps != null:
                long start = Stopwatch.GetTimestamp();
                batch = GamePlayTest.Advance(session, request.Steps);
                _updateMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                break;
            default: throw new InvalidOperationException("Invalid command for the current play state.");
        }
        _pending = State(batch);
        if (request.Capture)
        {
            if (!graphics || _running) throw new InvalidOperationException("Capture requires a paused graphics session.");
            _warmup = 5;
        }
        else Reply();
        return true;
    }

    private PlayResponse State(GamePlayResult? batch)
    {
        batch ??= new([GamePlayTest.Inspect(session)], []);
        var objects = game.Scene.Objects.Take(64).Select(obj =>
        {
            var p = obj.WorldMatrix.Translation;
            return new SceneItem(obj.Name, p.X, p.Y, obj.Enabled);
        }).ToArray();
        return new(revision, RuntimeFeature.IsDynamicCodeSupported, _running, batch, objects,
            game.Scene.Objects.Count, Metrics(), null, 0, 0);
    }

    private PlayMetrics Metrics() => new(GC.GetTotalMemory(false), GC.GetTotalAllocatedBytes(), _updateMs, _presented,
        _intervals.Count > 1 ? 1 / _intervals.Average() : null,
        _lastFrame.ProfilingEnabled ? _lastFrame.DrawCalls : null,
        _lastFrame.GpuRenderMicroseconds > 0 ? _lastFrame.GpuRenderMicroseconds / 1000 : null,
        _lastFrame.ProfilingEnabled ? _lastFrame.PresentationSequence : null, _lastFrame.DisplayedSequence);

    private void Reply()
    {
        _output.WriteLine(JsonSerializer.Serialize(_pending!, Protocol.Default.PlayResponse));
        _pending = null;
        ReadNext();
    }

    private void ReadNext()
    {
        _read = Task.Run(_input.ReadLine);
        // Wake only when the complete command is visible to the presentation thread.
        if (_graphics)
            _ = _read.ContinueWith(static _ => DuxelApp.RequestFrame(), TaskScheduler.Default);
    }

    private void OnSuspended()
    {
        _suspended = true;
        if (_pending != null)
        {
            // The command already ran. Report its result even if the surface was lost during capture.
            _pending = _pending with { CaptureUnavailable = true };
            _shot = null;
            Reply();
        }
        if (!Pump(true)) DuxelApp.Exit();
    }

#if !DUXEL_SURFACE_UNAVAILABLE
    [DllImport("user32.dll")]
    private static extern bool IsIconic(nint window);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint window);
#endif

    public override void Render(UiImmediateContext ui)
    {
#if !DUXEL_SURFACE_UNAVAILABLE
        // Duxel 0.7.11 delivers one input-only pass, then sleeps until restore. Keep the
        // simulation on its owning thread. A command wakes Wait immediately, even on EOF.
        while (_legacyWindow != 0 && IsIconic(_legacyWindow) && IsWindowVisible(_legacyWindow))
        {
            OnSuspended();
            if (DuxelApp.IsExitRequested) return;
            _read.Wait(50);
        }
#endif
        var size = ui.GetMainViewport().Size;
        GameInput liveInput = default;
        if (_liveInput && _running && size.X > 0 && size.Y > 0)
        {
            game.Viewport = new(0, 0, size.X, size.Y);
            liveInput = game.ReadInput(ui, default);
        }
        if (!ui.IsPresentationPass) return;
        if (_suspended)
        {
            _suspended = false;
            _previous = Stopwatch.GetTimestamp();
        }
        int count;
        do
        {
            count = ui.DrainPresentedFrames(_frames);
            for (int i = 0; i < count; i++)
            {
                _lastFrame = _frames[i];
                _presented++;
                if (_lastFrame.PresentationIntervalSeconds is > 0 and < double.PositiveInfinity)
                {
                    if (_intervals.Count == 60) _intervals.Dequeue();
                    _intervals.Enqueue(_lastFrame.PresentationIntervalSeconds);
                }
            }
        } while (count == _frames.Length);
        if (_pending == null && !Pump(true, liveInput)) { DuxelApp.Exit(); return; }
        if (size.X > 0 && size.Y > 0)
        {
            game.Viewport = new(0, 0, size.X, size.Y);
            game.Display.Apply(ui);
            game.Draw(ui, game.Viewport);
            if (_pending != null)
            {
                if (_warmup > 0 && --_warmup == 0)
                {
                    // A late callback belongs only to this request. Never write a stale PNG on restore.
                    var shot = new TaskCompletionSource<UiImageData>();
                    if (!_capture.Request(shot.SetResult)) throw new InvalidOperationException("Frame capture is busy.");
                    _shot = shot.Task;
                }
                if (_shot is { IsCompletedSuccessfully: true } completed)
                {
                    var image = completed.Result;
                    DuxelFrameCapture.SavePng(Path.Combine(directory, "frame.png"), image);
                    string hash = Convert.ToHexStringLower(SHA256.HashData(image.RgbaPixels));
                    _pending = _pending with { PixelHash = hash, Width = image.Width, Height = image.Height, Metrics = Metrics() };
                    _shot = null;
                    Reply();
                }
            }
        }
        if (_pending != null || _running && (_held != GameButtons.None || game.ContinuousRendering))
            DuxelApp.RequestFrame();
        else if (_running)
        {
            // Honor the game's idle deadline. A real-time control session
            // must still advance its clock when no input arrives. Wake halfway
            // through the catch-up budget to leave room for a late frame.
            var clock = session.Clock;
            double budget = Math.Min(.25, (double)clock.MaxStepsPerFrame / clock.Rate);
            ui.RequestFrameAt(ui.GetTime() + budget * .5);
        }
    }
}
