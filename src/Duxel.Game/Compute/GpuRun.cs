namespace Duxel.Game;

/// <summary>A mistake in a loop, such as an index outside an array.</summary>
internal sealed class GpuMistake(string text)
{
    /// <summary>The threads that have heard of it.</summary>
    private readonly HashSet<int> _heard = [];
    public string Text => text;
    public bool IsKnown => _heard.Count > 0;

    /// <summary>Whether this is new for the current thread.</summary>
    public bool Tell() => _heard.Add(Environment.CurrentManagedThreadId);
}

/// <summary>One run of a loop. The arrays that it changed lead here, so whoever reads them hears of a mistake.</summary>
internal sealed class GpuRun
{
    /// <summary>Runs that have led to the values this one used.</summary>
    private List<GpuRun>? _sources;
    private int _parts;
    private readonly int _thread = Environment.CurrentManagedThreadId;
    public GpuMistake? Mistake { get; private set; }

    /// <summary>The loop uses values from an earlier run.</summary>
    public void Use(GpuRun? source)
    {
        if (source != null && (source._parts > 0 || source.Mistake is { IsKnown: false })) (_sources ??= []).Add(source);
    }

    /// <summary>Whether the current thread has to hear of the mistake now: nobody has yet, or only others than the thread of the loop.</summary>
    public bool Tell() => Mistake != null && (!Mistake.IsKnown || _thread == Environment.CurrentManagedThreadId) && Mistake.Tell();

    /// <summary>A part of the loop was recorded.</summary>
    public void Begin() => _parts++;

    /// <summary>A part of the loop is done, and so is everything before it.</summary>
    /// <returns>The mistake if nobody can know it yet. One that follows from an earlier mistake does not count.</returns>
    public GpuMistake? Complete(string? text)
    {
        _parts--;
        if (_sources != null) foreach (var source in _sources) if (source.Mistake is { IsKnown: false } earlier) Mistake ??= earlier;
        _sources = null;
        return text == null || Mistake != null ? null : Mistake = new(text);
    }
}
