using Duxel.Core;

namespace Duxel.Game;

/// <summary>
/// A camera-independent GPU simulation. Append or truncate <see cref="Particles"/>
/// before drawing. All cameras in a frame share the same simulation step.
/// Dispose the field with its game or scene.
/// </summary>
public sealed class ParticleField2D : IDisposable
{
    private static long _sequence;
    private sealed class View(string id)
    {
        internal readonly string Id = id;
        internal UiGpuParticleFrame? Command;
        internal long Version;
    }

    private readonly View _moving, _paused;
    private readonly UiImmediateContext _ui;
    private UiGpuParticleFrame _step;
    private ulong _frameId;
    private bool _disposed;
    public UiGpuParticleSystem Particles => _step.System;

    public ParticleField2D(UiImmediateContext ui, ReadOnlySpan<UiGpuParticle> seeds, UiRect bounds,
        float radius, float speed, int sides = 5, int collisionIterations = 0, int maximumSides = 12)
    {
        ArgumentNullException.ThrowIfNull(ui);
        _ui = ui;
        long id = Interlocked.Increment(ref _sequence);
        _moving = new($"particles/{id}/step");
        _paused = new($"particles/{id}/pause");
        _step = new(new(seeds, maximumSides), bounds, 0, radius, speed, sides,
            CollisionIterations: collisionIterations);
        _step.Validate();
        _paused.Command = _step;
    }

    /// <summary>Adjust size and speed before submitting the first view. Live GPU positions survive the edit.</summary>
    public void SetMotion(float radius, float speed)
    {
        ObjectDisposedException.ThrowIf(Particles.IsDisposed, this);
        if (_step.Radius == radius && _step.Speed == speed) return;
        if (_frameId != 0 && _ui.GetDrawDataFrameId() == _frameId)
            throw new InvalidOperationException("Change particle settings before drawing this frame.");
        var changed = _step with { Radius = radius, Speed = speed, System = Particles };
        changed.Validate();
        _step = changed;
        _moving.Command = _paused.Command = null;
    }

    /// <summary>Pass simulation time elapsed since the last presentation, or zero when paused.
    /// A long stall advances decorative effects by at most 50 ms.</summary>
    public void Draw(UiCamera2D camera, float deltaSeconds)
    {
        ObjectDisposedException.ThrowIf(Particles.IsDisposed, this);
        if (!float.IsFinite(deltaSeconds) || deltaSeconds < 0)
            throw new ArgumentOutOfRangeException(nameof(deltaSeconds));
        if (!_ui.IsPresentationPass || !camera.TryCreateLayer(_ui.GetWindowDrawList().GetClipRect(), out var layer))
            return;

        var frameId = _ui.GetDrawDataFrameId();
        var delta = MathF.Min(deltaSeconds, .05f);
        var snapshot = Particles.CaptureSnapshot();
        if (_frameId == frameId && (_step.DeltaSeconds != delta || _step.Snapshot != snapshot))
            throw new InvalidOperationException("Use the same particle state and time step in every view of a frame.");
        // Cache only the immutable draw command. The GPU still advances the live
        // simulation for each presentation with a positive step.
        var view = delta == 0 ? _paused : _moving;
        if (view.Command?.DeltaSeconds != delta || view.Command.Snapshot != snapshot)
        {
            view.Command = _step with { System = Particles, DeltaSeconds = delta };
            view.Version++;
        }
        _step = view.Command;
        _frameId = frameId;
        var options = new UiLayerOptions(false, 1, default)
        {
            Scene3D = layer, FontAtlasIndependent = true, ContentVersion = view.Version
        };
        if (_ui.TryReplayLayer(view.Id, options)) return;
        bool draw = _ui.BeginLayer(view.Id, options);
        try
        {
            if (draw) _ui.GetWindowDrawList().AddGpuParticles(_step);
        }
        finally { _ui.EndLayer(); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Particles.Dispose();
        _ui.RemoveLayer(_moving.Id);
        _ui.RemoveLayer(_paused.Id);
    }
}
