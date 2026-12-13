namespace Duxel.Game;

/// <summary>Stores inputs by simulation tick. Playback never samples live controls or depends on rendering.</summary>
public sealed class InputTape<T> where T : unmanaged
{
    private readonly List<T> _frames = [];
    public int Rate { get; }
    public int Count => _frames.Count;
    public T this[long tick] => tick >= 0 && tick < Count
        ? _frames[(int)tick] : throw new ArgumentOutOfRangeException(nameof(tick));

    public InputTape(int rate, ReadOnlySpan<T> frames = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(rate);
        Rate = rate;
        foreach (var frame in frames) _frames.Add(frame);
    }

    public void Record(GameTick tick, T input)
    {
        if (tick.Rate != Rate || tick.Index != Count)
            throw new InvalidOperationException("Record exactly one input for each successive simulation tick.");
        _frames.Add(input);
    }

    public T Read(GameTick tick) => tick.Rate == Rate ? this[tick.Index]
        : throw new InvalidOperationException("Replay and clock rates must match.");

    public T[] ToArray() => _frames.ToArray();
    public void Clear() => _frames.Clear();
}
