using System.Collections.Concurrent;

namespace Duxel.Game;

internal sealed unsafe partial class GpuDevice
{
    /// <summary>Milliseconds of work that are worth a submission of their own.</summary>
    internal const double LongEnough = 2;
    /// <summary>Bytes on their way to the adapter that are worth a submission. Without one, the memory for them stays in use.</summary>
    private const long ManyBytes = 64 << 20;
    private const int Slots = 256, UniformBytes = 4 << 20, UniformRange = KernelTranslator.CapturedWords * 4, BlockBytes = 16 << 20, SmallReader = 1 << 20;

    /// <summary>A recorded loop on a number of elements. Mark is the time at which the adapter was done with it and those before it,
    /// or -1 if only the times of the loop itself are known.</summary>
    private record struct Recorded(KernelProgram? Program, long Items, GpuRun? Run, int Mark);

    /// <summary>Work that is given to the adapter together.</summary>
    private sealed class Batch
    {
        public nint List;
        public ulong Fence, Queries;
        public uint* Status;
        public ulong StatusAddress;
        /// <summary>Loops recorded so far, the first one after the last mark, and the number of marks.</summary>
        public int Count, Unmarked, Marks;
        public readonly Recorded[] Loops = new Recorded[Slots];
        public bool Recording, Running;
        /// <summary>The expected time of the recorded loops in milliseconds.</summary>
        public double Length;
        public long UniformEnd, Staged;
        public readonly List<Buffer> Blocks = [];
        public readonly List<IDisposable> Unused = [];
    }

    private readonly Batch[] _batches = new Batch[4];
    private readonly Stack<Buffer> _blocks = [];
    /// <summary>Buffers and programs whose owner was collected. Any thread may add to it.</summary>
    private readonly ConcurrentQueue<IDisposable> _released = [];
    private readonly HashSet<Buffer> _read = [], _written = [];
    private Buffer? _uniforms, _status, _block;
    private ulong _setLayout, _setPool, _set;
    private long _uniformHead, _uniformTail, _blockUsed;
    private int _turn;
    private Buffer? _reader;
    /// <summary>Not before this time, a larger reader is worth another attempt.</summary>
    private long _readerLater;
    /// <summary>The time after a loop does not wait for it. That is so with NVIDIA's driver 621.47. Null until a loop has shown it.</summary>
    private bool? _isEarly;
    /// <summary>Copies were recorded, but no barrier after them yet.</summary>
    private bool _copied;
    /// <summary>What loops with rays read and write. On Intel, copies have to wait for them.</summary>
    private readonly HashSet<Buffer> _traced = [];

    /// <summary>Mistakes in loops that nobody may have heard of.</summary>
    private readonly List<GpuMistake> _mistakes = [];

    /// <summary>How many adapters have failed, and how many of these failures the current thread has heard of.</summary>
    private static int _failures;
    [ThreadStatic] private static int _heard;
    internal static bool HasHeard => _heard == _failures;

    /// <summary>The adapter was reset, or lost track of its work in another way. Its values are gone and it takes no more work.</summary>
    internal bool Failed { get; private set; }

    /// <summary>Give up the adapter. The current thread gets an exception about it.</summary>
    internal void Lose()
    {
        if (!Failed) _failures++;
        Failed = true;
        _heard = _failures;
    }

    /// <summary>What the current thread hears of lost values.</summary>
    internal static InvalidOperationException Lost(string text)
    {
        _heard = _failures;
        return new(text);
    }

    /// <summary>For the calls that run work. After an error in one of them nobody knows what the adapter has done.</summary>
    private void Require(int result, string action)
    {
        try
        {
            Check(result, action);
        }
        catch
        {
            Lose();
            throw;
        }
    }

    /// <summary>Whether to repeat a call that found too little memory. Other work may end meanwhile and give some back.</summary>
    /// <param name="ends">The call waits for the oldest work itself.</param>
    private bool Again(int result, string action, ref int tries, bool ends = false)
    {
        if (Fault != null) result = Fault(result, action);
        if (result is not (-1 or -2) || tries == 3)
        {
            Judge(result, action);
            return false;
        }
        if (tries++ > 0 || ends) Thread.Sleep(5);
        else for (int i = 0; i < _batches.Length; i++) if (_batches[(_turn + i) % _batches.Length] is { Running: true } older) Complete(older);
        return true;
    }

    /// <summary>A small buffer of zeros that stands for arrays without elements.</summary>
    internal Buffer Nothing { get; private set; } = null!;
    internal const int NothingSize = 65536;

    private void Prepare()
    {
        _uniforms = Allocate(UniformBytes, Storage.Shared);
        _status = Allocate(4 * Slots * _batches.Length, Storage.Readback);
        _reader = Allocate(SmallReader, Storage.Readback);
        Nothing = Allocate(NothingSize, Storage.Upload);
        new Span<byte>(Nothing.Data, NothingSize).Clear();

        var binding = new Binding { Kind = 8, Count = 1, Stages = 0x20 };
        var layout = new SetLayoutInfo { Type = 32, Count = 1, Bindings = &binding };
        ulong id;
        Check(_vk.CreateSetLayout(_device, &layout, null, &id), "describe shader inputs");
        _setLayout = id;
        var size = new PoolSize { Kind = 8, Count = 1 };
        var pool = new SetPoolInfo { Type = 33, Sets = 1, Count = 1, Sizes = &size };
        Check(_vk.CreateSetPool(_device, &pool, null, &id), "reserve shader inputs");
        _setPool = id;
        ulong set = _setLayout;
        var info = new SetInfo { Type = 34, Pool = _setPool, Count = 1, Layouts = &set };
        Check(_vk.AllocateSets(_device, &info, &id), "reserve shader inputs");
        _set = id;
        var range = new BufferRange { Buffer = _uniforms.Handle, Size = UniformRange };
        var write = new SetWrite { Type = 35, Set = _set, Count = 1, Kind = 8, Buffers = &range };
        _vk.UpdateSets(_device, 1, &write, 0, null);

        for (int i = 0; i < _batches.Length; i++)
        {
            var batch = _batches[i] = new Batch { Status = (uint*)_status.Data + i * Slots, StatusAddress = _status.Address + (ulong)(i * Slots * 4) };
            var list = new CommandInfo { Type = 40, Pool = _pool, Count = 1 };
            nint handle;
            Check(_vk.AllocateCommands(_device, &list, &handle), "create a command list");
            batch.List = handle;
            var fence = new FenceInfo { Type = 8 };
            Check(_vk.CreateFence(_device, &fence, null, &id), "create a fence");
            batch.Fence = id;
            // Two for each loop, one for each mark and one for the end
            var queries = new QueryInfo { Type = 11, Kind = 2, Count = 3 * Slots + 1 };
            Check(_vk.CreateQueries(_device, &queries, null, &id), "measure time");
            batch.Queries = id;
        }
    }

    /// <summary>Free everything. The adapter is idle.</summary>
    private void Retire()
    {
        foreach (var batch in _batches)
        {
            if (batch == null) continue;
            if (batch.Fence != 0) _vk.DestroyFence(_device, batch.Fence, null);
            if (batch.Queries != 0) _vk.DestroyQueries(_device, batch.Queries, null);
        }
        foreach (var item in _alive.ToArray()) item.Dispose();
        if (_setPool != 0) _vk.DestroySetPool(_device, _setPool, null);
        if (_setLayout != 0) _vk.DestroySetLayout(_device, _setLayout, null);
    }

    /// <summary>Free a buffer or a program as soon as no recorded work needs it. May be called by any thread.</summary>
    internal void Release(IDisposable? unused)
    {
        if (unused != null) _released.Enqueue(unused);
    }

    private Batch Open()
    {
        if (Failed) throw Lost(WasReset);
        var batch = _batches[_turn];
        if (batch.Recording) return batch;
        if (batch.Running) Complete(batch);
        var info = new BeginInfo { Type = 42, Flags = 1 };
        int tries = 0;
        try
        {
            while (Again(_vk.Begin(batch.List, &info), "record commands", ref tries)) { }
        }
        catch (Exception error) when (error is not GpuMemoryException)
        {
            Lose();
            throw;
        }
        _vk.ResetQueries(batch.List, batch.Queries, 0, 3 * Slots + 1);
        new Span<uint>(batch.Status, Slots).Clear();
        batch.Count = batch.Unmarked = batch.Marks = 0;
        batch.Length = 0;
        batch.Staged = 0;
        batch.Recording = true;
        // Everything that was released before this point may still be used by earlier batches, never by later ones.
        while (_released.TryDequeue(out var unused)) batch.Unused.Add(unused);
        return batch;
    }

    /// <summary>Give the recorded work to the adapter without waiting for it.</summary>
    internal void Submit()
    {
        if (Failed) throw Lost(WasReset);
        var batch = _batches[_turn];
        if (!batch.Recording) return;
        // The CPU reads status words and copies after the fence.
        Mark(batch, 0x10000);
        Require(_vk.End(batch.List), "finish recording commands");
        batch.Recording = false;
        batch.UniformEnd = _uniformHead;
        if (_block != null)
        {
            batch.Blocks.Add(_block);
            _block = null;
        }
        nint list = batch.List;
        var info = new SubmitInfo { Type = 4, Commands = 1, Buffers = &list };
        int tries = 0;
        try
        {
            while (Again(_vk.Submit(_queue, 1, &info, batch.Fence), "start the work", ref tries)) { }
        }
        catch
        {
            Lose();
            throw;
        }
        batch.Running = true;
        _turn = (_turn + 1) % _batches.Length;
    }

    private void Complete(Batch batch)
    {
        ulong fence = batch.Fence;
        int tries = 0;
        try
        {
            while (Again(_vk.WaitFences(_device, 1, &fence, 1, ulong.MaxValue), "finish the work", ref tries, true)) { }
        }
        catch
        {
            Lose();
            throw;
        }
        // Waiting may succeed although the adapter was reset, but then there is no time at the end.
        var marks = stackalloc ulong[batch.Marks];
        Require(_vk.GetQueries(_device, batch.Queries, 2 * Slots, (uint)batch.Marks, (nuint)(8 * batch.Marks), marks, 8, 3), "measure time");
        Require(_vk.ResetFences(_device, 1, &fence), "reset a fence");
        batch.Running = false;
        _uniformTail = Math.Max(_uniformTail, batch.UniformEnd);
        foreach (var block in batch.Blocks)
        {
            // Large blocks were made for one transfer.
            if (block.Size == BlockBytes && _blocks.Count < 4) _blocks.Push(block);
            else block.Dispose();
        }
        batch.Blocks.Clear();
        foreach (var unused in batch.Unused) unused.Dispose();
        batch.Unused.Clear();
        if (batch.Count == 0) return;
        var times = stackalloc ulong[2 * batch.Count];
        Require(_vk.GetQueries(_device, batch.Queries, 0, (uint)(2 * batch.Count), (nuint)(16 * batch.Count), times, 8, 3), "measure time");
        for (int i = 0; i < batch.Count; i++)
        {
            var (program, items, run, mark) = batch.Loops[i];
            if (program == null) continue;
            double begin = At(times[2 * i]), end = At(times[2 * i + 1]);
            if (mark >= 0)
            {
                bool isFirst = i == 0 || batch.Loops[i - 1].Mark != mark, isLast = i + 1 == batch.Count || batch.Loops[i + 1].Mark != mark;
                double done = At(marks[mark]);
                if (isFirst && isLast && done - begin > .02) _isEarly = done - end > end - begin;
                // Then the end of a loop shows in the time after the next one.
                if (_isEarly == true) (begin, end) = (end, isLast ? done : At(times[2 * i + 3]));
                else if (_isEarly == null && isLast) end = done;
            }
            program.Measured(end - begin, items);
            if (run?.Complete(batch.Status[i] == 0 ? null : program.Describe(batch.Status[i])) is not { } mistake) continue;
            _mistakes.RemoveAll(m => m.IsKnown);
            // Nobody asks for so many.
            if (_mistakes.Count < Slots) _mistakes.Add(mistake);
        }
        Array.Clear(batch.Loops, 0, batch.Count);

        // Milliseconds. The clock of the adapter starts again at zero after its last digit.
        double At(ulong time) => (time - *times & _clock) * (double)_tick / 1e6;
    }

    /// <summary>A mistake that nobody has heard of. Now the current thread has.</summary>
    internal string? TakeMistake()
    {
        _mistakes.RemoveAll(m => m.IsKnown);
        return _mistakes.Count > 0 && _mistakes[0].Tell() ? _mistakes[0].Text : null;
    }

    /// <summary>Wait for all recorded work.</summary>
    internal void Finish()
    {
        Submit();
        for (int i = 0; i < _batches.Length; i++)
        {
            var batch = _batches[(_turn + i) % _batches.Length];
            if (batch.Running) Complete(batch);
        }
        _traced.Clear();
        while (_released.TryDequeue(out var unused)) unused.Dispose();
    }

    /// <summary>Wait until everything in the given stages is done, and write down the time.</summary>
    private void Mark(Batch batch, uint stages)
    {
        // Another kind of barrier does not let NVIDIA's driver 621.47 wait before it writes the time.
        Separate(batch, stages, 0x4000, stages == 0x800 ? 0x40u : 0x10000, 0x2000);
        for (; batch.Unmarked < batch.Count; batch.Unmarked++) batch.Loops[batch.Unmarked].Mark = batch.Marks;
        _vk.WriteTime(batch.List, 0x800, batch.Queries, (uint)(2 * Slots + batch.Marks++));
    }

    private void Separate(Batch batch, uint sourceStages, uint targetStages, uint source, uint target)
    {
        var barrier = new Barrier { Type = 46, Source = source, Destination = target };
        _vk.PipelineBarrier(batch.List, sourceStages, targetStages, 0, 1, &barrier, 0, null, 0, null);
    }

    /// <summary>A loop with rays was recorded. On Intel, copies of what it uses have to wait for its end.</summary>
    internal void Trace(List<Buffer> used)
    {
        if (IsIntel) _traced.UnionWith(used);
    }

    /// <summary>Order this work after earlier work on the same buffers. Loops without anything in common overlap.</summary>
    /// <param name="copies">Drivers order copies in another way. Building a tree counts as a loop, clearing as a copy.</param>
    internal void Order(ReadOnlySpan<Buffer> reads, ReadOnlySpan<Buffer> writes, bool copies = false)
    {
        // Intel's driver 32.0.101.8826 starts a copy before a loop with rays is done, in spite of any barrier.
        if (copies && _traced.Count > 0 && (_traced.Overlaps(reads.ToArray()) || _traced.Overlaps(writes.ToArray()))) Finish();
        var batch = Open();
        if (copies && batch.Unmarked < batch.Count)
        {
            if (_isEarly == false) batch.Unmarked = batch.Count;
            else Mark(batch, 0x800);
        }
        // A barrier of NVIDIA's driver 621.47 misses a copy when another loop stands between them.
        bool wait = _copied && !copies;
        foreach (var buffer in reads) wait |= _written.Contains(buffer);
        foreach (var buffer in writes) wait |= _written.Contains(buffer) || _read.Contains(buffer);
        if (wait)
        {
            // Shaders and copies, all writes before all reads and writes. The same for trees when there are any.
            if (_hasTrees) Separate(batch, 0x2001800, 0x2001800, 0x401040, 0x601860);
            else Separate(batch, 0x1800, 0x1800, 0x1040, 0x1860);
            _read.Clear();
            _written.Clear();
            _copied = false;
        }
        _copied |= copies;
        foreach (var buffer in reads) _read.Add(buffer);
        foreach (var buffer in writes) _written.Add(buffer);
    }

    /// <summary>Memory for data on its way to the adapter. It stays valid until the current batch is done.</summary>
    private (Buffer Buffer, long Offset) Stage(long size)
    {
        size = size + 255 & ~255L;
        if (Open().Staged >= ManyBytes) Submit();
        Open().Staged += size;
        if (_block != null && _blockUsed + size <= _block.Size)
        {
            _blockUsed += size;
            return (_block, _blockUsed - size);
        }
        if (size > BlockBytes)
        {
            var large = Allocate(size, Storage.Upload);
            Open().Blocks.Add(large);
            return (large, 0);
        }
        if (_block != null) Open().Blocks.Add(_block);
        _block = null;
        _block = _blocks.TryPop(out var ready) ? ready : Allocate(BlockBytes, Storage.Upload);
        _blockUsed = size;
        return (_block, 0);
    }

    internal void Upload(Buffer target, ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty) return;
        Order([], [target], true);
        var (buffer, offset) = Stage(data.Length);
        data.CopyTo(new Span<byte>(buffer.Data + offset, data.Length));
        var region = stackalloc ulong[3] { (ulong)offset, target.Offset, (ulong)data.Length };
        _vk.CopyBuffer(Open().List, buffer.Handle, target.Handle, 1, region);
    }

    internal void Copy(Buffer source, Buffer target)
    {
        if (source.Size == 0) return;
        Order([source], [target], true);
        var region = stackalloc ulong[3] { source.Offset, target.Offset, (ulong)source.Size };
        _vk.CopyBuffer(Open().List, source.Handle, target.Handle, 1, region);
    }

    internal void Clear(Buffer target)
    {
        if (target.Size == 0) return;
        Order([], [target], true);
        _vk.FillBuffer(Open().List, target.Handle, target.Offset, (ulong)(target.Size + 3 & ~3L), 0);
    }

    /// <summary>Wait for the newest values of a buffer and copy them.</summary>
    internal void Download(Buffer source, Span<byte> data)
    {
        if (_reader!.Size < data.Length && Environment.TickCount64 >= _readerLater)
        {
            try
            {
                var larger = Allocate(data.Length, Storage.Readback);
                _reader.Dispose();
                _reader = larger;
            }
            catch (GpuMemoryException)
            {
                // The one that is there takes several turns.
                _readerLater = Environment.TickCount64 + 10_000;
            }
        }
        var region = stackalloc ulong[3];
        for (int at = 0; at < data.Length; at += (int)region[2])
        {
            (region[0], region[2]) = (source.Offset + (ulong)at, (ulong)Math.Min(data.Length - at, _reader.Size));
            Order([source], [], true);
            _vk.CopyBuffer(Open().List, source.Handle, _reader.Handle, 1, region);
            Finish();
            new ReadOnlySpan<byte>(_reader.Data, (int)region[2]).CopyTo(data[at..]);
        }
    }

    /// <summary>Put captured values where the next loops of this batch find them.</summary>
    internal uint Capture(ReadOnlySpan<uint> words)
    {
        if (Open().Count == Slots) Submit();
        long size = ((long)words.Length * 4 + _uniformAlignment - 1) / _uniformAlignment * _uniformAlignment, room = UniformBytes - UniformRange;
        while (true)
        {
            // A block never crosses the end of the ring.
            long start = _uniformHead % room + size > room ? (_uniformHead / room + 1) * room : _uniformHead;
            if (start + size - _uniformTail <= room)
            {
                _uniformHead = start + size;
                words.CopyTo(new Span<uint>(_uniforms!.Data + start % room, words.Length));
                return (uint)(start % room);
            }
            Submit();
            var oldest = _batches.Where(b => b.Running).MinBy(b => b.UniformEnd) ?? throw new InvalidOperationException("The adapter has no room for captured values.");
            Complete(oldest);
        }
    }

    /// <summary>Run a program on a range of elements that is expected to take the given time.</summary>
    internal void Dispatch(KernelProgram program, GpuRun? run, uint captured, int left, int top, int right, int bottom, int wide, int high, double length)
    {
        var batch = Open();
        int slot = batch.Count++;
        batch.Loops[slot] = new(program, (long)(right - left) * (bottom - top), run, -1);
        run?.Begin();
        _vk.BindPipeline(batch.List, 1, program.Code.Pipeline);
        ulong set = _set;
        _vk.BindSets(batch.List, 1, program.Code.Layout, 0, 1, &set, 1, &captured);
        var constants = stackalloc uint[6];
        (constants[0], constants[1], constants[2], constants[3]) = ((uint)left, (uint)top, (uint)right, (uint)bottom);
        *(ulong*)(constants + 4) = batch.StatusAddress + (ulong)(4 * slot);
        _vk.Push(batch.List, program.Code.Layout, 0x20, 0, 24, constants);
        // Both times wait for the work before them, so loops that overlap are not counted twice.
        _vk.WriteTime(batch.List, 0x800, batch.Queries, (uint)(2 * slot));
        _vk.Dispatch(batch.List, (uint)((right - left + wide - 1) / wide), (uint)((bottom - top + high - 1) / high), 1);
        _vk.WriteTime(batch.List, 0x800, batch.Queries, (uint)(2 * slot + 1));
        // The adapter begins while the CPU records the next loops, and one batch never comes near the limit of two seconds.
        batch.Length += length;
        if (batch.Length >= LongEnough) Submit();
    }
}
