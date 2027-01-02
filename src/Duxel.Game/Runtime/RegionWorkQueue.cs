namespace Duxel.Game;

public enum RegionPriority { Occlusion, Visible, Background }

/// <summary>
/// Call on the render thread. Use one key for a scene slot or one per affected region. Request replaces
/// the complete input snapshot for that key. Preparation must return promptly and can finish elsewhere.
/// Attach creates an independently owned resource. Prepared data is released after attachment or discard.
/// Call TryClose until it returns true before destroying the renderer. Callbacks must not reenter this queue.
/// </summary>
public sealed class RegionWorkQueue<TKey, TInput, TPrepared, TResource> : IDisposable
    where TKey : notnull where TResource : class, IDisposable
{
    private sealed class Slot
    {
        public long Revision;
        public long Published;
        public TResource? Visible;
        public Exception? Error;
        public LinkedListNode<RequestData>? Waiting;
        public CancellationTokenSource? Active;
    }

    private readonly record struct RequestData(TKey Key, TInput Input, RegionPriority Priority, long Revision);
    private sealed record Worker(TKey Key, long Revision, RegionPriority Priority, CancellationTokenSource Cancel, Task<TPrepared> Job);

    private readonly int _thread = Environment.CurrentManagedThreadId;
    private readonly Dictionary<TKey, Slot> _slots = [];
    private readonly LinkedList<RequestData>[] _ready = [new(), new(), new()];
    private readonly List<Worker> _workers = [];
    private readonly Func<TInput, CancellationToken, Task<TPrepared>> _prepare;
    private readonly Func<TKey, TPrepared, TResource> _attach;
    private readonly int _parallelism;
    private long _nextRevision;
    private bool _closing, _busy;

    public RegionWorkQueue(Func<TInput, CancellationToken, Task<TPrepared>> prepare,
        Func<TKey, TPrepared, TResource> attach, int parallelism = 2)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(parallelism, 1);
        _parallelism = parallelism;
        _prepare = prepare ?? throw new ArgumentNullException(nameof(prepare));
        _attach = attach ?? throw new ArgumentNullException(nameof(attach));
    }

    public int WaitingCount => _ready[0].Count + _ready[1].Count + _ready[2].Count;
    public int RunningCount => _workers.Count;
    public long CoalescedCount { get; private set; }
    public long DiscardedCount { get; private set; }

    /// <summary>The last good image is available during preparation and after failure.</summary>
    public TResource? Visible(TKey key) => Lookup(key)?.Visible;

    /// <summary>Only the requested revision can supply collision or selection data.</summary>
    public TResource? Current(TKey key) => Lookup(key) is { } s && s.Published == s.Revision ? s.Visible : null;

    public long PublishedRevision(TKey key) => Lookup(key)?.Published ?? 0;
    public Exception? LastError(TKey key) => Lookup(key)?.Error;

    private Slot? Lookup(TKey key)
    {
        CheckAccess();
        return _slots.GetValueOrDefault(key);
    }

    /// <summary>New snapshots inherit the highest waiting priority for this key.</summary>
    public long Request(TKey key, TInput input, RegionPriority priority = RegionPriority.Visible)
    {
        CheckAccess();
        ArgumentOutOfRangeException.ThrowIfGreaterThan((uint)priority, (uint)RegionPriority.Background);
        long revision = checked(++_nextRevision);
        if (!_slots.TryGetValue(key, out var slot)) _slots.Add(key, slot = new());
        if (slot.Waiting is { } old)
        {
            priority = (RegionPriority)Math.Min((int)priority, (int)old.Value.Priority);
            old.List!.Remove(old);
            CoalescedCount++;
        }
        slot.Revision = revision;
        slot.Error = null;
        slot.Waiting = _ready[(int)priority].AddLast(new RequestData(key, input, priority, revision));
        _busy = true;
        try { Cancel(slot); }
        finally { _busy = false; }
        return revision;
    }

    public void Remove(TKey key)
    {
        CheckAccess();
        if (!_slots.Remove(key, out var slot)) return;
        if (slot.Waiting is { } old) old.List!.Remove(old);
        _busy = true;
        try
        {
            try { Cancel(slot); }
            finally { slot.Visible?.Dispose(); }
        }
        finally { _busy = false; }
    }

    private static void Cancel(Slot slot)
    {
        var source = slot.Active;
        slot.Active = null;
        source?.Cancel();
    }

    /// <summary>Run once per frame. The budget bounds new preparations and completed jobs separately.</summary>
    public int Process(int budget = 1)
    {
        CheckAccess();
        ArgumentOutOfRangeException.ThrowIfLessThan(budget, 1);
        _busy = true;
        try
        {
            int started = 0, finished = 0, published = 0;
            while (finished < budget)
            {
                if (started < budget && _workers.Count < _parallelism && TryStart()) started++;
                else if (TryFinish(out bool applied))
                {
                    if (applied) published++;
                    finished++;
                }
                else break;
            }
            return published;
        }
        finally { _busy = false; }
    }

    private bool TryStart()
    {
        foreach (var queue in _ready)
        {
            if (queue.First == null) continue;
            var request = queue.First.Value;
            queue.RemoveFirst();
            var slot = _slots[request.Key];
            slot.Waiting = null;
            var cancel = slot.Active = new CancellationTokenSource();
            Task<TPrepared> job;
            try { job = _prepare(request.Input, cancel.Token) ?? throw new InvalidOperationException("Missing preparation task."); }
            catch (Exception error) { job = Task.FromException<TPrepared>(error); }
            _workers.Add(new(request.Key, request.Revision, request.Priority, cancel, job));
            return true;
        }
        return false;
    }

    private bool TryFinish(out bool published)
    {
        published = false;
        int best = -1;
        for (int i = 0; i < _workers.Count; i++)
            if (_workers[i].Job.IsCompleted && (best < 0 || _workers[i].Priority < _workers[best].Priority)) best = i;
        if (best < 0) return false;
        var work = _workers[best];
        _workers.RemoveAt(best);
        work.Cancel.Dispose();
        var slot = _slots.GetValueOrDefault(work.Key);
        bool latest = !_closing && slot?.Revision == work.Revision;
        if (!latest) DiscardedCount++;
        else slot!.Active = null;
        if (!work.Job.IsCompletedSuccessfully)
        {
            var error = work.Job.Exception?.GetBaseException() ?? new TaskCanceledException(work.Job);
            if (latest) slot!.Error = error;
            return true;
        }

        var data = work.Job.Result;
        try
        {
            if (!latest) return true;
            TResource replacement;
            try { replacement = _attach(work.Key, data) ?? throw new InvalidOperationException("Missing region resource."); }
            catch (Exception error) { slot!.Error = error; return true; }
            var previous = slot!.Visible;
            slot.Visible = replacement;
            slot.Published = work.Revision;
            published = true;
            previous?.Dispose();
        }
        finally { (data as IDisposable)?.Dispose(); }
        return true;
    }

    /// <summary>Cancel immediately. Poll on the render thread to release any late results without blocking.</summary>
    public bool TryClose()
    {
        CheckAccess(allowClosing: true);
        _busy = _closing = true;
        try
        {
            foreach (var queue in _ready) queue.Clear();
            foreach (var slot in _slots.Values)
            {
                Cancel(slot);
                var previous = slot.Visible;
                slot.Visible = null;
                previous?.Dispose();
            }
            _slots.Clear();
            while (TryFinish(out _)) { }
            return _workers.Count == 0;
        }
        finally { _busy = false; }
    }

    public void Dispose()
    {
        if (!TryClose()) throw new InvalidOperationException("Keep calling TryClose on the render thread until all preparations finish.");
    }

    private void CheckAccess(bool allowClosing = false)
    {
        if (_thread != Environment.CurrentManagedThreadId || _busy)
            throw new InvalidOperationException("Only the render thread can operate the queue outside callbacks.");
        ObjectDisposedException.ThrowIf(_closing && !allowClosing, this);
    }
}
