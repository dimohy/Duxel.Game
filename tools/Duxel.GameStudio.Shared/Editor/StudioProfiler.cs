using Duxel.Core;

namespace Duxel.GameStudio;

/// <summary>Match UI measurements to accepted presentations by draw-data ID, even when
/// the renderer lags or skips a submission. GPU timestamps are the latest available.</summary>
internal sealed class StudioProfiler
{
    private readonly record struct Submission(ulong Id, double Milliseconds, long Bytes, int Visible, long Ticks);
    internal readonly record struct Timing(double Ui, double Gpu);
    private readonly Submission[] _pending = new Submission[128];
    private readonly UiRendererFrameMetrics[] _queue = new UiRendererFrameMetrics[32];
    internal const int Capacity = 120;
    private readonly Timing[] _samples = new Timing[Capacity];
    private int _next;
    private ulong _dropped;
    internal int Count { get; private set; }
    internal bool Frozen { get; set; }
    internal UiRendererFrameMetrics Last { get; private set; }
    internal long UiBytes { get; private set; }
    internal int Visible { get; private set; }
    internal long Ticks { get; private set; }
    internal ulong Missed { get; private set; }

    internal void Reset()
    {
        _next = Count = 0;
        Frozen = false;
        Last = default;
        Missed = 0;
        Array.Clear(_pending);
    }

    internal void Submit(ulong id, double milliseconds, long bytes, int visible, long ticks)
        => _pending[id % (ulong)_pending.Length] = new(id, milliseconds, bytes, visible, ticks);

    internal void Observe(UiImmediateContext ui)
    {
        var dropped = ui.GetOverwrittenPresentationSampleCount();
        if (dropped > _dropped) Missed += dropped - _dropped;
        _dropped = dropped;
        int received;
        do
        {
            received = ui.DrainPresentedFrames(_queue);
            if (Frozen) continue;
            for (int i = 0; i < received; i++)
            {
                ref readonly var m = ref _queue[i];
                if (m.DrawDataFrameId == 0 || m.PresentationReused) continue;
                ref readonly var frame = ref _pending[m.DrawDataFrameId % (ulong)_pending.Length];
                if (frame.Id == 0) continue; // Still draining the preceding scene.
                if (frame.Id != m.DrawDataFrameId) { Missed++; continue; }
                Last = m;
                UiBytes = frame.Bytes;
                Visible = frame.Visible;
                Ticks = frame.Ticks;
                double gpu = m.GpuRenderMicroseconds * .001;
                _samples[_next] = new(frame.Milliseconds, gpu > 0 && double.IsFinite(gpu) ? gpu : double.NaN);
                _next = (_next + 1) % _samples.Length;
                if (Count < _samples.Length) Count++;
            }
        } while (received == _queue.Length);
    }

    internal Timing Recent(int index) => index < Count ? _samples[(_next + _samples.Length - 1 - index) % _samples.Length]
        : new(double.NaN, double.NaN);

    internal Timing Percentile95()
    {
        Span<double> cpu = stackalloc double[_samples.Length];
        Span<double> gpu = stackalloc double[_samples.Length];
        int gpuCount = 0;
        for (int i = 0; i < Count; i++)
        {
            cpu[i] = _samples[i].Ui;
            if (double.IsFinite(_samples[i].Gpu)) gpu[gpuCount++] = _samples[i].Gpu;
        }
        static double Pick(Span<double> data)
        {
            if (data.IsEmpty) return double.NaN;
            data.Sort();
            return data[(int)Math.Ceiling(data.Length * .95) - 1];
        }
        return new(Pick(cpu[..Count]), Pick(gpu[..gpuCount]));
    }
}

public sealed partial class StudioScreen
{
    private readonly StudioProfiler _profiler = new();
    public bool ExpandedProfile { get; set; }
    private int _profileScroll;
    public bool ShowConsole { get; private set; }
    public int ProfileSamples => _profiler.Count;

    private void LiveLabel(UiRect area, string text, UiColor color, UiItemHorizontalAlign align = UiItemHorizontalAlign.Left)
    {
        // Rapidly changing metrics stay on the short-lived cache, including during scaling.
        float size = Math.Clamp(12 * _ui.TextScale, 12, Math.Clamp(area.Width / 9, 12, 15));
        _ui.DrawTextAlignedWithShortCache(area, text, color, align, UiItemVerticalAlign.InkCenter, size);
    }

    private void Diagnostics(UiRect area)
    {
        float x = area.X + 14, y = area.Y, w = area.Width - 28;
        Line(area.X, y, area.X + area.Width, y, Edge);
        ShowConsole = PanelTabs(x, y, "Profiler", "Console", ShowConsole);
        if (!ShowConsole && Button(new(x + w - 62, y + 7, 28, 27), "", _profiler.Frozen ? Icon.Play : Icon.Pause,
            selected: _profiler.Frozen, accent: _profiler.Frozen ? Gold : Muted, quiet: true,
            action: "Freeze profiler", hint: _profiler.Frozen ? "Resume profiling" : "Freeze profiler"))
            _profiler.Frozen = !_profiler.Frozen;
        if (Button(new(x + w - 30, y + 7, 28, 27), "", ExpandedProfile ? Icon.Cross : Icon.Expand, quiet: true,
            action: "Expand diagnostics", hint: ExpandedProfile ? "Restore side panel" : "Expand diagnostics"))
        {
            ExpandedProfile = !ExpandedProfile;
            _profileScroll = 0;
            return;
        }
        y += 40;
        if (ShowConsole)
        {
            int lines = (int)((area.Height - 44) / 22);
            if (_log.Count == 0) Label(new(x, y, w, 24), "Ready", Mint, 12);
            for (int i = Math.Max(0, _log.Count - lines); i < _log.Count; i++, y += 22)
                Label(new(x, y, w, 22), _log[i], _log[i].StartsWith('!') ? Coral : Muted, 12);
            return;
        }
        if (_profiler.Count == 0)
        {
            Label(new(x, y, w, 32), "Waiting for a frame", Muted, 13);
            return;
        }
        var m = _profiler.Last;
        var graph = new UiRect(x, y + 26, w, ExpandedProfile ? 92 : Math.Max(23, area.Height - 144));
        int selected = Over(graph) ? (int)MathF.Round(Math.Clamp((graph.X + w - 3 - _mouse.X) / (w - 6), 0, 1)
            * (_profiler.Count - 1)) : -1;
        var last = _profiler.Recent(Math.Max(0, selected));
        float column = w * .5f;
        Dot(x + 4, y + 11, 3, Mint);
        Dot(x + column + 4, y + 11, 3, Blue);
        LiveLabel(new(x + 12, y, column - 12, 22), $"UI  {Milliseconds(last.Ui)}", Mint);
        LiveLabel(new(x + column + 12, y, column - 12, 22), $"GPU  {Milliseconds(last.Gpu)}", Blue);
        var p95 = _profiler.Percentile95();
        Plot(graph, p95, selected);
        y = graph.Y + graph.Height + 5;

        if (!ExpandedProfile)
        {
            void Pair(string a, string b)
            {
                LiveLabel(new(x, y, column, 21), a, Text);
                LiveLabel(new(x + column, y, column, 21), b, Muted);
                y += 21;
            }
            Pair(m.ProfilingEnabled ? $"Draws  {m.DrawCalls}" : "Draws  —", $"Upload  {Bytes(m.DynamicUploadBytes + m.StagingUploadBytes)}");
            if (m.MeshInstances > 0)
            {
                Pair($"Meshes  {m.MeshInstances}", $"Tris  {m.MeshTriangles}");
                Pair($"Shadows  {m.ShadowDrawCalls}", $"Post  {m.MeshPostPasses}");
            }
            else
            {
                Pair($"Sprites  {m.SpriteInstances}", $"Particles  {m.GpuParticleCount}");
                Pair($"Visible  {_profiler.Visible}", $"Ticks  {_profiler.Ticks}");
            }
            return;
        }

        var body = new UiRect(x, y, w, area.Y + area.Height - y);
        if (Over(body)) _profileScroll -= (int)(_ui.GetMouseWheel() * 44);
        float height = m.MeshInstances > 0 ? 558 : 536;
        _profileScroll = Math.Clamp(_profileScroll, 0, (int)Math.Max(0, height - body.Height));
        _draw.PushClipRect(body);
        y -= _profileScroll;
        Row(_profiler.Frozen ? "Frozen" : "History", $"{_profiler.Count} frames", _profiler.Frozen ? Gold : Mint);
        Row("UI p95", Milliseconds(p95.Ui));
        Row("GPU p95", Milliseconds(p95.Gpu));
        Row("Present interval", Milliseconds(m.PresentationIntervalSeconds * 1000));
        Row("UI allocated", Bytes((ulong)_profiler.UiBytes));
        Row("Renderer allocated", m.RendererAllocatedBytes is { } allocated ? Bytes((ulong)allocated) : "—");
        Row("Missed records", _profiler.Missed.ToString(), _profiler.Missed == 0 ? Muted : Gold);
        Divider("Frame");
        Row("Framebuffer", $"{m.FramebufferSize.Width} × {m.FramebufferSize.Height}");
        Row("MSAA", $"{m.MsaaSamples}×");
        Row("Draw calls", m.ProfilingEnabled ? m.DrawCalls.ToString() : "—");
        Row("Dynamic uploads", Bytes(m.DynamicUploadBytes));
        Row("Staging uploads", Bytes(m.StagingUploadBytes));
        Row("Resident hits", m.ResidentHits.ToString());
        Row("Simulation ticks", _profiler.Ticks.ToString());
        if (m.MeshInstances > 0)
        {
            Divider("3D scene");
            Row("Mesh instances", m.MeshInstances.ToString());
            Row("Triangles", m.MeshTriangles.ToString());
            Row("Mesh draws", m.MeshDrawCalls.ToString());
            Row("Shadow draws", m.ShadowDrawCalls.ToString());
            Row("Post passes", m.MeshPostPasses.ToString());
            Row("Geometry uploads", Bytes(m.MeshGeometryUploadBytes));
            Row("Instance uploads", Bytes(m.MeshInstanceUploadBytes));
            Row("Effect targets", Bytes(m.MeshEffectTargetBytes));
        }
        else
        {
            Divider("2D scene");
            Row("Visible", _profiler.Visible.ToString());
            Row("Sprite instances", m.SpriteInstances.ToString());
            Row("Particles", m.GpuParticleCount.ToString());
            Row("Compute dispatches", m.GpuParticleDispatches.ToString());
            Row("Particle uploads", Bytes(m.GpuParticleInitialUploadBytes));
            Row("Culled layers", m.CulledLayerLists.ToString());
        }
        _draw.PopClipRect();
        if (height > body.Height)
            Box(new(area.X + area.Width - 6, body.Y + _profileScroll * body.Height / height, 3,
                body.Height * body.Height / height), Edge, 1);

        void Row(string name, string value, UiColor? color = null)
        {
            Label(new(x, y, w * .58f, 22), name, Muted, 12);
            LiveLabel(new(x + w * .58f, y, w * .42f, 22), value, color ?? Text, UiItemHorizontalAlign.Right);
            y += 22;
        }
        void Divider(string name)
        {
            Line(x, y + 4, x + w, y + 4, Edge);
            Label(new(x, y + 6, w, 26), name, Blue, 13);
            y += 32;
        }
    }

    private void Plot(UiRect graph, StudioProfiler.Timing p95, int selected)
    {
        Box(graph, Field, 4);
        int n = _profiler.Count;
        float pitch = (graph.Width - 6) / Math.Max(1, n - 1);
        double max = Math.Max(.25, 1.25 * Math.Max(p95.Ui, double.IsFinite(p95.Gpu) ? p95.Gpu : 0));
        float bottom = graph.Y + graph.Height - 3, scale = (float)((graph.Height - 6) / max);
        Line(graph.X, graph.Y + graph.Height / 2, graph.X + graph.Width, graph.Y + graph.Height / 2, Surface);
        // Submit the bars together before the GPU polyline to avoid a primitive
        // pipeline switch for each sample. Mark peaks above the chart in gold.
        float barWidth = Math.Clamp(pitch * .72f, 1, 5);
        for (int i = 0; i < n; i++)
        {
            var value = _profiler.Recent(i);
            float x = graph.X + graph.Width - 3 - pitch * i;
            float h = (float)Math.Min(max, value.Ui) * scale;
            Box(new(x - barWidth / 2, bottom - h, barWidth, h), new(72, 191, 163, 174));
            if (value.Ui > max || value.Gpu > max) Box(new(x - 1.5f, graph.Y + 1, 3, 3), Gold);
        }
        Span<UiVector2> points = stackalloc UiVector2[StudioProfiler.Capacity];
        int length = 0;
        for (int i = 0; i <= n; i++)
        {
            var gpu = _profiler.Recent(i).Gpu;
            if (double.IsFinite(gpu))
                points[length++] = new(graph.X + graph.Width - 3 - pitch * i, bottom - (float)Math.Min(max, gpu) * scale);
            else if (length > 0)
            {
                _draw.AddPolyline(points[..length], false, Blue, 1.6f);
                length = 0;
            }
        }
        if (selected >= 0)
        {
            float x = graph.X + graph.Width - 3 - pitch * selected;
            Line(x, graph.Y + 1, x, bottom, Text);
        }
    }

    private static string Milliseconds(double ms) => double.IsFinite(ms) && ms > 0 ? $"{ms:F2} ms" : "—";
    private static string Bytes(ulong bytes) => bytes >= 1024 * 1024 ? $"{bytes / 1048576d:F1} MiB"
        : bytes >= 1024 ? $"{bytes / 1024d:F1} KiB" : $"{bytes} B";
}
