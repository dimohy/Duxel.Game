using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using Duxel.App;
using Duxel.Core;
using Duxel.Game;
using Duxel.Game.Content;
using Duxel.GameStudio;

/// <summary>Correlate presentation records with the UI callback that produced each draw-data ID.</summary>
internal sealed class StudioBenchmark : UiScreen, IDisposable
{
    private readonly record struct Frame(ulong Id, long Tick, long Tap, double Cpu, long Allocation, int Visible);
    private readonly record struct Sample(double Interval, double UiMs, double EndToEndMs, double KeyMs, double GpuMs,
        long UiBytes, long RendererBytes, ulong Upload, int Draws, int Visible,
        int MeshInstances, int MeshDraws, long MeshTriangles, ulong GeometryBytes, ulong InstanceBytes,
        int Particles, int ParticleDispatches, ulong ParticleUpload, int SpriteInstances,
        int ShadowDraws, int PostPasses, ulong EffectBytes);
    private readonly GameSession _session;
    private StudioGame _game;
    private readonly string _folder;
    private readonly Sample[] _samples;
    private readonly UiRendererFrameMetrics[] _queue = new UiRendererFrameMetrics[64];
    private readonly Frame[] _pending = new Frame[128];
    private readonly GameInputMap _bindings = new();
    private CityInputProbe? _probe;
    private StudioCanvas? _canvas;
    private const int Warmup = 60;
    private int _produced, _observed, _keysSent, _keysPresented;
    private long _lastTap, _before;
    private nint _window;
    public bool Complete { get; private set; }

    public StudioBenchmark(SceneEditor editor, int frames)
    {
        if (frames is < 120 or > 10000) throw new ArgumentOutOfRangeException(nameof(frames), "Choose 120 to 10000 presentations.");
        _game = StudioGame.Create(editor.Document);
        _game.ValidatePlay();
        _session = new(_game);
        _folder = editor.FilePath == null ? Environment.CurrentDirectory : Path.GetDirectoryName(editor.FilePath)!;
        _samples = new Sample[frames];
    }

    public void WindowCreated(nint handle) => _window = handle;

    private void Observe(UiImmediateContext ui)
    {
        int count = ui.DrainPresentedFrames(_queue);
        if (ui.GetOverwrittenPresentationSampleCount() != 0) throw new InvalidOperationException("Missing presentation records.");
        for (int i = 0; i < count; i++)
        {
            ref var m = ref _queue[i];
            if (m.DrawDataFrameId == 0) continue;
            ref var f = ref _pending[m.DrawDataFrameId % (ulong)_pending.Length];
            if (f.Id != m.DrawDataFrameId || m.PresentationTimestampTicks < f.Tick)
                throw new InvalidOperationException($"Unmatched presentation {m.DrawDataFrameId}.");
            if (++_observed < Warmup) continue;
            if (_observed == Warmup) { _before = GC.GetTotalMemory(false); continue; }
            if (!m.ProfilingEnabled || m.RendererAllocatedBytes == null || m.PresentationIntervalSeconds <= 0)
                throw new InvalidOperationException("Missing renderer frame metrics or presentation interval.");
            double key = f.Tap == 0 ? 0 : Stopwatch.GetElapsedTime(f.Tap, m.PresentationTimestampTicks).TotalMilliseconds;
            if (key > 0) _keysPresented++;
            _samples[_observed - Warmup - 1] = new(m.PresentationIntervalSeconds * 1000, f.Cpu,
                Stopwatch.GetElapsedTime(f.Tick, m.PresentationTimestampTicks).TotalMilliseconds, key,
                m.GpuRenderMicroseconds * .001, f.Allocation, m.RendererAllocatedBytes.Value,
                m.DynamicUploadBytes + m.StagingUploadBytes, m.DrawCalls, f.Visible, m.MeshInstances, m.MeshDrawCalls,
                m.MeshTriangles, m.MeshGeometryUploadBytes, m.MeshInstanceUploadBytes,
                m.GpuParticleCount, m.GpuParticleDispatches, m.GpuParticleInitialUploadBytes, m.SpriteInstances,
                m.ShadowDrawCalls, m.MeshPostPasses, m.MeshEffectTargetBytes);
            if (_observed - Warmup != _samples.Length) continue;
            if (_game is CityGame && (_keysPresented == 0 || _keysPresented != _keysSent))
                throw new InvalidOperationException($"Native input did not reach presentation ({_keysPresented}/{_keysSent}).");
            Print(m);
            Complete = true;
            DuxelApp.Exit();
            return;
        }
    }

    public override void Render(UiImmediateContext ui)
    {
        if (Complete) return;
        var size = ui.GetMainViewport().Size;
        var area = new UiRect(0, 0, size.X, size.Y);
        var native = _game is CityGame ? _bindings.Read(ui, area) : default;
        if (!ui.IsPresentationPass) return;
        Observe(ui);
        if (Complete) return;
        if (++_produced > (Warmup + _samples.Length) * 3) throw new TimeoutException("Insufficient presentations.");
        if (_canvas == null)
        {
            _canvas = new(ui);
            _canvas.LoadImages(_game.Document, _folder);
            if (_game is CityGame) _probe = new(_window);
        }
        float scale = Math.Min(size.X / _game.ViewSize.X, size.Y / _game.ViewSize.Y);
        if (_probe != null && _lastTap == 0 && _observed > Warmup &&
            _observed < Warmup + _samples.Length - 30 && _observed % 30 == 1)
        {
            _lastTap = _probe.Tap();
            _keysSent++;
        }
        long start = Stopwatch.GetTimestamp(), allocation = GC.GetAllocatedBytesForCurrentThread();
        float angle = _produced * .018f;
        GameInput input = _game is CityGame ? new(new(MathF.Cos(angle), MathF.Sin(angle))) : default;
        if (_game is WindpostGame flight)
        {
            if (_session.Finished)
            {
                if (!flight.Won) throw new InvalidOperationException("The benchmark missed the delivery route.");
                _game = flight = new WindpostGame(flight.Document);
                _session.Load(flight);
            }
            var delta = flight.SpatialTransforms[flight.Next].Translation - flight.Position;
            input = new(new Vector2(delta.X, -delta.Y) * .53f);
        }
        long tap = 0;
        if (_lastTap != 0)
        {
            if (native.WasPressed(GameButtons.Next))
            {
                tap = _lastTap;
                _lastTap = 0;
                input = input with { Pressed = GameButtons.Next };
            }
            else if (Stopwatch.GetElapsedTime(_lastTap).TotalSeconds > 3)
                throw new TimeoutException("The benchmark window did not receive its input.");
        }
        var previous = (_game as CityGame)?.Tool;
        _session.Advance(1d / 60, input);
        if (tap > 0 && previous == ((CityGame)_game).Tool) throw new InvalidOperationException("Input did not change the city toolbar.");
        var focus = _game.CameraFocus;
        _game.SetCamera(new(area, new(focus.X, focus.Y), scale * _game.PlayZoom));
        _game.Draw(_canvas, true);
        var id = ui.GetDrawDataFrameId();
        _pending[id % (ulong)_pending.Length] = new(id, start, tap, Stopwatch.GetElapsedTime(start).TotalMilliseconds,
            GC.GetAllocatedBytesForCurrentThread() - allocation, _game.VisibleCount);
        DuxelApp.RequestFrame();
    }

    private void Print(UiRendererFrameMetrics m)
    {
        long now = GC.GetTotalMemory(false);
        Console.WriteLine($"Scene={_game.Document.Template} samples={_samples.Length} warmup={Warmup} " +
            $"size={m.FramebufferSize.Width}x{m.FramebufferSize.Height} MSAA={m.MsaaSamples} mode={m.PresentationMode} " +
            $"managed_start={_before} managed_end={now}");
        Console.WriteLine("metric,count,p50,p95,max");
        void Metric(string name, Func<Sample, double> metric, bool nonzero = false)
        {
            var data = _samples.Select(metric).Where(x => !nonzero || x > 0).Order().ToArray();
            if (data.Length == 0) { Console.WriteLine($"{name},0,n/a,n/a,n/a"); return; }
            double P(double p) => data[(int)Math.Ceiling(data.Length * p) - 1];
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{name},{data.Length},{P(.5):F4},{P(.95):F4},{data[^1]:F4}"));
        }
        Metric("queue_present_interval_ms", f => f.Interval);
        Metric("simulation_and_ui_ms", f => f.UiMs);
        Metric("simulation_to_queue_present_ms", f => f.EndToEndMs);
        if (_game is CityGame) Metric("native_key_to_queue_present_ms", f => f.KeyMs, true);
        Metric("gpu_ms", f => f.GpuMs, true);
        Metric("simulation_and_ui_allocated_bytes", f => f.UiBytes);
        Metric("renderer_allocated_bytes", f => f.RendererBytes);
        Metric("dynamic_and_staging_upload_bytes", f => f.Upload);
        Metric("draws", f => f.Draws);
        Metric("visible", f => f.Visible);
        if (_samples.Any(f => f.SpriteInstances > 0)) Metric("sprite_instances", f => f.SpriteInstances);
        if (_samples.Any(f => f.Particles > 0))
        {
            Metric("particles", f => f.Particles);
            Metric("particle_dispatches", f => f.ParticleDispatches);
            Metric("particle_upload_bytes", f => f.ParticleUpload);
        }
        if (_game is WindpostGame)
        {
            Metric("mesh_instances", f => f.MeshInstances);
            Metric("mesh_draws", f => f.MeshDraws);
            Metric("mesh_triangles", f => f.MeshTriangles);
            Metric("mesh_geometry_upload_bytes", f => f.GeometryBytes);
            Metric("mesh_instance_upload_bytes", f => f.InstanceBytes);
            Metric("shadow_draws", f => f.ShadowDraws);
            Metric("post_passes", f => f.PostPasses);
            Metric("mesh_effect_target_bytes", f => f.EffectBytes);
        }
    }

    public void Dispose()
    {
        _session.Dispose();
        _probe?.Dispose();
    }
}
