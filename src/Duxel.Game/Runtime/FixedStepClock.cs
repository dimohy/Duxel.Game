namespace Duxel.Game;

/// <summary>One simulation tick. Time is derived from the tick index, never from the number of renders.</summary>
public readonly record struct GameTick(long Index, int Rate)
{
    public float DeltaSeconds => 1f / Rate;
    public double TimeSeconds => (double)Index / Rate;
}

/// <summary>Drives a simulation independently of presentation. The owner calls Advance once per host frame.</summary>
public sealed class FixedStepClock
{
    private double _fraction;
    private bool _advancing;

    public int Rate { get; }
    public int MaxStepsPerFrame { get; }
    public long Ticks { get; private set; }
    public long DroppedTicks { get; private set; }
    public bool Paused { get; set; }
    public double TimeSeconds => (double)Ticks / Rate;
    public double Interpolation => _fraction;

    public FixedStepClock(int rate = 120, int maxStepsPerFrame = 16)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(rate);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxStepsPerFrame);
        Rate = rate;
        MaxStepsPerFrame = maxStepsPerFrame;
    }

    public void Reset()
    {
        if (_advancing) throw new InvalidOperationException("Cannot reset during a tick.");
        Ticks = DroppedTicks = 0;
        _fraction = 0;
        Paused = false;
    }

    /// <summary>Return false from update to finish on that tick and discard the rest of this frame.</summary>
    public int Advance(double seconds, Func<GameTick, bool> update)
    {
        ArgumentNullException.ThrowIfNull(update);
        if (_advancing) throw new InvalidOperationException("Simulation updates cannot be nested.");
        if (!double.IsFinite(seconds) || seconds < 0 || seconds * Rate > int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(seconds));
        if (Paused || seconds == 0) return 0;

        // Accumulate in ticks. Snap only roundoff at integer boundaries so 30/60/144 Hz
        // partitions of the same duration consume exactly the same recorded inputs.
        var pending = _fraction + seconds * Rate;
        var due = (long)Math.Floor(pending + 1e-9);
        _fraction = Math.Max(0, pending - due);
        var steps = (int)Math.Min(due, MaxStepsPerFrame);
        // A stalled host must not backlog minutes of simulation. Skip only whole ticks
        // of wall time; don't skip indices in the recording or change the physics dt.
        DroppedTicks += due - steps;
        _advancing = true;
        try
        {
            for (int i = 0; i < steps; ++i)
            {
                var more = update(new(Ticks, Rate));
                ++Ticks;
                if (!more || Paused)
                {
                    _fraction = 0;
                    return i + 1;
                }
            }
            return steps;
        }
        finally { _advancing = false; }
    }
}
