namespace Duxel.Game;

public interface IGameSimulation
{
    /// <returns>False to finish the simulation on this tick.</returns>
    bool Update(GameTick time, GameInput input);
}

/// <summary>Owns a simulation. Draw as many views of it as needed after each Advance.</summary>
public sealed class GameSession : IDisposable
{
    private readonly Func<GameTick, bool> _step;
    private GameInput _pending;
    private InputTape<GameInput>? _playback;
    private bool _updating, _disposed;
    public IGameSimulation Simulation { get; private set; }
    public FixedStepClock Clock { get; }
    public InputTape<GameInput>? Recording { get; private set; }
    public bool Finished { get; private set; }

    public GameSession(IGameSimulation simulation, int rate = 120, int maxStepsPerFrame = 16)
    {
        Clock = new(rate, maxStepsPerFrame);
        Simulation = simulation ?? throw new ArgumentNullException(nameof(simulation));
        _step = Update;
    }

    /// <summary>Replace the entire world, releasing its resources. Pass a fresh simulation for replay.</summary>
    public void Load(IGameSimulation next, InputTape<GameInput>? playback = null)
    {
        CheckIdle();
        ArgumentNullException.ThrowIfNull(next);
        if (ReferenceEquals(next, Simulation)) throw new ArgumentException("Supply a fresh simulation.", nameof(next));
        if (playback != null && (playback.Rate != Clock.Rate || playback.Count == 0))
            throw new ArgumentException("A nonempty recording at the session rate is required.", nameof(playback));
        (Simulation as IDisposable)?.Dispose();
        Simulation = next;
        Clock.Reset();
        _pending = default;
        Finished = false;
        Recording = null;
        _playback = playback;
    }

    public InputTape<GameInput> StartRecording()
    {
        CheckIdle();
        if (Clock.Ticks != 0 || _playback != null) throw new InvalidOperationException("Record from the start of a live scene.");
        return Recording ??= new(Clock.Rate);
    }

    public int Advance(double seconds, GameInput input = default)
    {
        CheckIdle();
        if (Finished || Clock.Paused) return 0;
        // A high-refresh display can produce zero ticks, or a slow frame several.
        // Buffer edges until the next tick, then consume once while preserving held input.
        _pending = _pending.Then(input);
        _updating = true;
        try { return Clock.Advance(seconds, _step); }
        finally { _updating = false; }
    }

    private bool Update(GameTick tick)
    {
        var input = _playback?.Read(tick) ?? _pending;
        _pending = _pending with { Pressed = 0, Released = 0, Wheel = 0,
            PointerDelta = default, Relative = false, DragCancelled = false };
        Recording?.Record(tick, input);
        Finished = !Simulation.Update(tick, input) || (_playback != null && tick.Index + 1 >= _playback.Count);
        return !Finished;
    }

    private void CheckIdle()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_updating) throw new InvalidOperationException("Change the scene between simulation frames.");
    }

    public void Dispose()
    {
        if (_disposed) return;
        CheckIdle();
        _disposed = true;
        (Simulation as IDisposable)?.Dispose();
    }
}
