namespace Duxel.Game;

/// <summary>An effect crossed on a track's raw timeline. Index addresses the supplied offsets.
/// Cycle starts at zero. A ping-pong cycle includes both directions.</summary>
public readonly record struct MotionCue(int Index, long Cycle, long Milliseconds);

/// <summary>Delivers visual or audio cues between updates, never simulation rewards or damage.
/// Reuse one cursor per action, and one callback across frames. It does not run a clock.</summary>
public sealed class MotionCueCursor
{
    private readonly int _period;
    private readonly bool _repeats;
    private readonly int[] _offsets;
    private long _previous;
    private long _epoch;
    private int _start;
    private bool _reverse, _active, _dispatching;

    /// <param name="track">Offsets use elapsed time within one period, before easing.</param>
    /// <param name="offsets">Strictly increasing milliseconds from 0 to the duration.
    /// For repeating tracks, use the duration for a wrap and omit zero.</param>
    public MotionCueCursor(MotionTrack track, ReadOnlySpan<int> offsets)
    {
        _period = track.DurationMilliseconds;
        _repeats = track.Playback != MotionPlayback.Switch;
        if (_period <= 0) throw new ArgumentException("Initialize the track.", nameof(track));
        if (offsets.IsEmpty) throw new ArgumentException("Supply at least one cue.", nameof(offsets));
        int last = _repeats ? 0 : -1;
        foreach (int offset in offsets)
        {
            if (offset <= last || offset > _period) throw new ArgumentOutOfRangeException(nameof(offsets));
            last = offset;
        }
        _offsets = offsets.ToArray();
    }

    /// <summary>Start after the initial phase, or skip through the join time if supplied.
    /// Call again for a new action or a change of direction. Epoch and times are nonnegative.</summary>
    public void Start(MotionState state, long? joinedAtMilliseconds = null)
    {
        if (_dispatching) throw new InvalidOperationException("Finish dispatching before restarting.");
        if (state.EpochMilliseconds < 0 || !(state.Phase is >= 0 and <= 1))
            throw new ArgumentOutOfRangeException(nameof(state));
        if (joinedAtMilliseconds < 0) throw new ArgumentOutOfRangeException(nameof(joinedAtMilliseconds));
        _epoch = state.EpochMilliseconds;
        _previous = Math.Max(_epoch, joinedAtMilliseconds ?? _epoch);
        _reverse = !state.Enabled;
        _active = !_reverse || !_repeats;
        // Resolve the replicated float once, to the nearest track millisecond.
        _start = (int)Math.Round((double)state.Phase * _period, MidpointRounding.AwayFromZero);
        if (_repeats && _start == _period) _start = 0;
    }

    public void Cancel() => _active = false;

    /// <summary>Emit crossings in (previous, now], ignoring stale effects. Set the age to
    /// zero for exact instants only. Repeated or older frame times do not rewind the cursor.
    /// The interval is consumed even if the callback cancels or throws.</summary>
    public void Advance(long nowMilliseconds, Action<MotionCue> emit, int maximumAgeMilliseconds = 250)
    {
        ArgumentNullException.ThrowIfNull(emit);
        ArgumentOutOfRangeException.ThrowIfNegative(maximumAgeMilliseconds);
        if (_dispatching) throw new InvalidOperationException("Cannot recursively dispatch cues.");
        if (!_active || nowMilliseconds <= _previous) return;
        long first = Math.Max(_previous + 1, nowMilliseconds - maximumAgeMilliseconds) - _epoch;
        long last = nowMilliseconds - _epoch;
        _previous = nowMilliseconds;
        // Skip whole cycles arithmetically, even after a very late reconnect.
        long cycle = CycleAt(first), end = CycleAt(last);
        _dispatching = true;
        try
        {
            for (; cycle <= end && _active; cycle++)
            {
                long origin = (long)((Int128)cycle * _period - _start);
                for (int i = 0; i < _offsets.Length && _active; ++i)
                {
                    int index = _reverse ? _offsets.Length - 1 - i : i;
                    int offset = _offsets[index];
                    if (!_reverse && origin > last - offset) break;
                    long time = _reverse ? _start - offset : origin + offset;
                    if (time > last) break;
                    if (time >= first) emit(new(index, cycle, _epoch + time));
                }
            }
        }
        finally { _dispatching = false; }

        long CycleAt(long time) => _repeats ? (long)(((ulong)(time - 1) + (uint)_start) / (uint)_period) : 0;
    }
}
