namespace Duxel.Game;

/// <summary>Nearest-rank percentiles of presentation intervals and their reciprocal FPS, in ascending order.</summary>
public readonly record struct GameFrameStats(int Count, double Fps, double P95Fps, double P99Fps,
    double P95Milliseconds, double P99Milliseconds);

/// <summary>Bounded samples from successful presentations. No work on simulation ticks and no sorting until queried.</summary>
public sealed class GameFrameHistory
{
    private readonly double[] _intervals;
    private readonly double[] _sorted;
    private int _index;
    private double _total;
    public int Count { get; private set; }

    public GameFrameHistory(int capacity = 240)
    {
        if (capacity is < 1 or > 65536) throw new ArgumentOutOfRangeException(nameof(capacity));
        _intervals = new double[capacity];
        _sorted = new double[capacity];
    }

    public void Reset() { Count = _index = 0; _total = 0; }

    public void Record(double seconds)
    {
        if (seconds is not (> 0 and < double.PositiveInfinity)) return;
        if (Count == _intervals.Length) _total -= _intervals[_index];
        else Count++;
        _total += seconds;
        _intervals[_index] = seconds;
        _index = (_index + 1) % _intervals.Length;
    }

    public GameFrameStats Read()
    {
        if (Count == 0) return default;
        _intervals.AsSpan(0, Count).CopyTo(_sorted);
        _sorted.AsSpan(0, Count).Sort();
        int p95 = (Count * 95 + 99) / 100, p99 = (Count * 99 + 99) / 100;
        return new(Count, Count / _total, 1 / _sorted[Count - p95], 1 / _sorted[Count - p99],
            _sorted[p95 - 1] * 1000, _sorted[p99 - 1] * 1000);
    }
}
