using System.Diagnostics;
using System.Runtime.CompilerServices;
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
    private volatile string? _hash;
    private int _width, _height;
    private bool _running, _graphics, _liveInput;
    private GameButtons _held;
    private long _previous;
    private double _updateMs;

    public void Run(bool graphics)
    {
        _graphics = graphics;
        ReadNext();
        if (graphics)
        {
            var options = game.Display.Bind(GameWindow.Options(this, game.Document.Name + "  /  Studio"));
            DuxelApp.Run(options with
            {
                Renderer = options.Renderer with { CollectFrameMetrics = true },
                Frame = options.Frame with { Capture = _capture }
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
        if (_running)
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
        batch ??= new([GamePlayTest.Inspect(session)], []);
        var objects = game.Scene.Objects.Take(64).Select(obj =>
        {
            var p = obj.WorldMatrix.Translation;
            return new SceneItem(obj.Name, p.X, p.Y, obj.Enabled);
        }).ToArray();
        _pending = new(revision, RuntimeFeature.IsDynamicCodeSupported, _running, batch, objects,
            game.Scene.Objects.Count, Metrics(), null, 0, 0);
        if (request.Capture)
        {
            if (!graphics || _running) throw new InvalidOperationException("Capture requires a paused graphics session.");
            _warmup = 5;
        }
        else Reply();
        return true;
    }

    private PlayMetrics Metrics() => new(GC.GetTotalMemory(false), GC.GetTotalAllocatedBytes(), _updateMs, _presented,
        _intervals.Count > 1 ? 1 / _intervals.Average() : null,
        _lastFrame.ProfilingEnabled ? _lastFrame.DrawCalls : null,
        _lastFrame.GpuRenderMicroseconds > 0 ? _lastFrame.GpuRenderMicroseconds / 1000 : null);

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

    public override void Render(UiImmediateContext ui)
    {
        var size = ui.GetMainViewport().Size;
        GameInput liveInput = default;
        if (_liveInput && _running && size.X > 0 && size.Y > 0)
        {
            game.Viewport = new(0, 0, size.X, size.Y);
            liveInput = game.ReadInput(ui, default);
        }
        if (!ui.IsPresentationPass) return;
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
                if (_warmup > 0 && --_warmup == 0 && !_capture.Request(image =>
                {
                    DuxelFrameCapture.SavePng(Path.Combine(directory, "frame.png"), image);
                    _width = image.Width;
                    _height = image.Height;
                    _hash = Convert.ToHexStringLower(SHA256.HashData(image.RgbaPixels));
                })) throw new InvalidOperationException("Frame capture is busy.");
                if (_hash is { } hash)
                {
                    _pending = _pending with { PixelHash = hash, Width = _width, Height = _height, Metrics = Metrics() };
                    _hash = null;
                    Reply();
                }
            }
        }
        if (_running || _pending != null) DuxelApp.RequestFrame();
    }
}
