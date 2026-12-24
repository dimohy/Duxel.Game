namespace Duxel.Game;

internal interface IGpuArray
{
    GpuTable Table { get; }
}

/// <summary>The storage of a GpuArray and where its newest values are.</summary>
internal sealed unsafe class GpuTable(int length, int size)
{
    /// <summary>Sums are collected as whole numbers of this part of one.</summary>
    public const float SumScale = 262144;

    private enum Place { Zero, Cpu, Adapter, Both }

    public readonly int Length = length;
    private readonly long _bytes = (long)length * size;
    private readonly int _size = size;
    private Place _newest = Place.Zero;
    private GpuDevice? _device;
    private GpuDevice.Buffer? _buffer, _sums;
    /// <summary>The adapter or the CPU has sums that are not part of the values yet.</summary>
    private volatile bool _summed, _cpuSummed;
    private byte* _data;
    private int[]? _cpuSums;
    private bool _disposed, _lost;

    /// <summary>The CPU may read and change the values directly.</summary>
    public volatile bool IsOpen;
    /// <summary>The same, but sums may be missing. This is enough for elements that nothing is added to.</summary>
    public volatile bool IsHere;
    /// <summary>The last loop on the adapter that changed the values.</summary>
    public GpuRun? Origin { get; private set; }

    /// <summary>Whole numbers or parts of values in a buffer that belongs to another table.</summary>
    public static GpuTable Alias(GpuDevice device, GpuDevice.Buffer buffer, int length) =>
        new(length, 4) { _device = device, _buffer = buffer, _newest = Place.Adapter };

    /// <summary>The pinned memory of the managed array.</summary>
    public void Attach(byte* data) => _data = data;

    private Span<byte> Data => new(_data, (int)_bytes);

    /// <summary>The address for programs. The contents follow in Prepare.</summary>
    public ulong Reach(GpuDevice device)
    {
        Check();
        _device = device;
        return (_buffer ??= device.Allocate(_bytes, GpuDevice.Storage.Local)).Address;
    }

    public ulong ReachSums(GpuDevice device)
    {
        Reach(device);
        if (_sums != null) return _sums.Address;
        _sums = device.Allocate(_bytes, GpuDevice.Storage.Local);
        device.Clear(_sums);
        return _sums.Address;
    }

    public GpuDevice.Buffer Buffer => _buffer!;
    public GpuDevice.Buffer Sums => _sums!;

    private void Check()
    {
        if (_disposed) throw new ObjectDisposedException("GpuArray");
        if (_device is not { Failed: true }) return;
        // The adapter was reset and everything on it is gone.
        _lost |= _summed || _newest == Place.Adapter;
        _newest = _newest is Place.Both or Place.Cpu ? Place.Cpu : Place.Zero;
        _summed = false;
        _buffer = _sums = null;
        _device = null;
    }

    /// <summary>A reset has taken the only values.</summary>
    public bool IsLost
    {
        get
        {
            Check();
            return _lost;
        }
    }

    private void CheckValues()
    {
        if (IsLost) throw GpuDevice.Lost("The values were lost when the graphics adapter was reset. Clear the array or copy new values to it.");
    }

    /// <summary>Throw when a mistake in a loop has led to the values.</summary>
    public void CheckOrigin()
    {
        if (Origin?.Tell() == true) throw new InvalidOperationException(Origin.Mistake!.Text);
    }

    /// <summary>Bring the newest values to the adapter before a program uses them.</summary>
    public void Prepare(GpuDevice device, bool read, bool written, bool summed)
    {
        // A loop that only writes may fill the array anew. But first its thread has to hear of the loss, because the elements that the loop
        // leaves out would have kept their values.
        if (read || summed || written && !GpuDevice.HasHeard) CheckValues();
        bool used = read || written;
        CollectCpuSums();
        IsOpen = IsHere = false;
        if (used && _summed) Collect();
        if (used)
        {
            if (_newest == Place.Zero)
            {
                device.Clear(_buffer!);
                _newest = Place.Adapter;
            }
            else if (_newest == Place.Cpu)
            {
                device.Upload(_buffer!, Data);
                _newest = Place.Both;
            }
        }
    }

    /// <summary>A loop is about to change the values. Everything that it needs is ready.</summary>
    public void Change(GpuRun run, bool written, bool summed)
    {
        if (written) (_newest, _lost) = (Place.Adapter, false);
        _summed |= summed;
        if (written || summed) Origin = run;
    }

    /// <summary>Add the sums on the adapter to the values.</summary>
    private void Collect()
    {
        int count = (int)(_bytes / 4);
        if (_newest == Place.Zero) _device!.Clear(_buffer!);
        else if (_newest == Place.Cpu) _device!.Upload(_buffer!, Data);
        _newest = Place.Adapter;
        Gpu.Collect(_device!, new(Alias(_device!, _buffer!, count)), new(Alias(_device!, _sums!, count)));
        _summed = false;
    }

    /// <summary>Bring the newest values to the CPU.</summary>
    public void Fetch()
    {
        CheckValues();
        if (_summed) Collect();
        if (_newest == Place.Zero)
        {
            Data.Clear();
            _newest = Place.Cpu;
        }
        else if (_newest == Place.Adapter)
        {
            _device!.Download(_buffer!, Data);
            _newest = Place.Both;
        }
        AddCpuSums();
    }

    /// <summary>Copy the newest values without keeping them on the CPU.</summary>
    public bool TryCopy(Span<byte> target)
    {
        CheckValues();
        CollectCpuSums();
        if (_summed) Collect();
        if (_newest != Place.Adapter) return false;
        _device!.Download(_buffer!, target);
        return true;
    }

    /// <summary>Send new values to the adapter without keeping them on the CPU.</summary>
    public void Replace(GpuDevice device, ReadOnlySpan<byte> values)
    {
        Clear();
        Reach(device);
        device.Upload(_buffer!, values);
        _newest = Place.Adapter;
    }

    /// <summary>Copy to an array with elements of the same size and number. False when only the CPU can do it.</summary>
    public bool TryCopy(GpuTable target)
    {
        CheckValues();
        CollectCpuSums();
        if (_summed) Collect();
        if (this == target) return true;
        if (_newest == Place.Cpu) return false;
        if (_newest != Place.Zero)
        {
            try
            {
                target.Reach(_device!);
            }
            catch (GpuMemoryException)
            {
                return false;
            }
        }
        target.Clear();
        target.Origin = Origin;
        if (_newest == Place.Zero) return true;
        _device!.Copy(_buffer!, target._buffer!);
        target._newest = Place.Adapter;
        return true;
    }

    /// <summary>The same on the CPU. Both arrays have memory there.</summary>
    public void CopyTo(GpuTable target)
    {
        Fetch();
        target.Clear();
        target.Origin = Origin;
        Data.CopyTo(target.Data);
        target._newest = Place.Cpu;
    }

    /// <summary>The CPU is about to change values.</summary>
    public void Open()
    {
        Fetch();
        _newest = Place.Cpu;
        IsHere = IsOpen = true;
        // A loop on the CPU may add to other elements at this moment.
        Interlocked.MemoryBarrier();
        if (_cpuSummed) IsOpen = false;
    }

    public void Clear()
    {
        Check();
        _newest = Place.Zero;
        Origin = null;
        IsOpen = IsHere = _lost = false;
        if (_cpuSummed) Array.Clear(_cpuSums!);
        _cpuSummed = false;
        if (!_summed) return;
        _summed = false;
        _device!.Clear(_sums!);
    }

    /// <summary>The CPU is about to replace all values.</summary>
    public void Overwrite()
    {
        Clear();
        _newest = Place.Cpu;
        IsHere = IsOpen = true;
    }

    /// <summary>Loops on the CPU have a place for their sums.</summary>
    public bool HasCpuSums => Volatile.Read(ref _cpuSums) != null;
    public void MakeCpuSums() => Volatile.Write(ref _cpuSums, _cpuSums ?? new int[_bytes / 4]);

    /// <summary>The same sum as on the adapter, for loops that run on the CPU.</summary>
    public void AddOnCpu(int index, ReadOnlySpan<float> parts)
    {
        var sums = _cpuSums!;
        int at = checked(index * (_size / 4));
        for (int i = 0; i < parts.Length; i++) Interlocked.Add(ref sums[at + i], (int)MathF.Round(parts[i] * SumScale));
        if (_cpuSummed && !IsOpen) return;
        // The next read collects the sums first. The order matters, see Open.
        _cpuSummed = true;
        IsOpen = false;
    }

    private void CollectCpuSums()
    {
        if (_cpuSummed) Fetch();
    }

    private void AddCpuSums()
    {
        if (!_cpuSummed) return;
        _cpuSummed = false;
        Interlocked.MemoryBarrier();
        var sums = _cpuSums!;
        var values = (float*)_data;
        for (int i = 0; i < sums.Length; i++) if (Volatile.Read(ref sums[i]) != 0) values[i] += Interlocked.Exchange(ref sums[i], 0) * (1 / SumScale);
        _newest = Place.Cpu;
    }

    public void Release()
    {
        _disposed = true;
        IsOpen = IsHere = false;
        _device?.Release(_buffer);
        _device?.Release(_sums);
        _buffer = _sums = null;
    }
}
