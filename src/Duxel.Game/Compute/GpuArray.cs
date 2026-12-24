using System.Runtime.InteropServices;

namespace Duxel.Game;

/// <summary>Values for loops in <see cref="Gpu"/>. They stay on the graphics adapter between loops and come back when the CPU reads
/// them. Loops write their results here. The array starts with zeros and holds at most 2 GB.</summary>
public sealed unsafe class GpuArray<T> : IGpuArray, IDisposable where T : unmanaged
{
    private readonly GpuTable _table;
    private T[]? _values;

    public GpuArray(int length)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        if ((long)length * sizeof(T) > Array.MaxLength) throw new ArgumentOutOfRangeException(nameof(length), "A GpuArray holds at most 2 GB.");
        _table = new(length, sizeof(T));
    }

    public GpuArray(ReadOnlySpan<T> values) : this(values.Length) => values.CopyTo(Span);

    internal GpuArray(GpuTable table)
    {
        _table = table;
        GC.SuppressFinalize(this);
    }

    // The constructor may have stopped before there was a table.
    ~GpuArray() => _table?.Release();

    GpuTable IGpuArray.Table => _table;
    internal GpuTable Table => _table;

    public int Length => _table.Length;

    /// <summary>The graphics adapter was reset, and only it had the values. Clear the array or copy new values to it.</summary>
    public bool IsLost
    {
        get
        {
            lock (Gpu.Gate) return _table.IsLost;
        }
    }

    /// <summary>One element. Outside loops this waits for the adapter if a loop changed the array. Do not keep the ref while another
    /// loop runs.</summary>
    public ref T this[int index]
    {
        get
        {
            if (!_table.IsOpen) Open();
            return ref _values![index];
        }
    }

    /// <summary>One element for loops on the CPU that also add to other elements.</summary>
    internal ref T Apart(int index)
    {
        if (!_table.IsHere) Open();
        return ref _values![index];
    }

    /// <summary>All values for reading. Take them again after each loop that changes the array.</summary>
    public ReadOnlySpan<T> Values
    {
        get
        {
            lock (Gpu.Gate)
            {
                Attach();
                _table.Fetch();
                _table.CheckOrigin();
                return _values;
            }
        }
    }

    /// <summary>All values for reading and changing. The next loop sends them to the adapter again. Take the span again after it,
    /// because changes in an old one are not noticed.</summary>
    public Span<T> Span
    {
        get
        {
            if (!_table.IsOpen) Open();
            return _values;
        }
    }

    /// <summary>Replace all values. They go to the graphics adapter directly when there is one.</summary>
    public void CopyFrom(ReadOnlySpan<T> source)
    {
        if (source.Length != Length) throw new ArgumentException("The source differs in length.", nameof(source));
        lock (Gpu.Gate)
        {
            try
            {
                if (Gpu.IsAvailable)
                {
                    _table.Replace(Gpu.Device()!, MemoryMarshal.AsBytes(source));
                    GC.KeepAlive(this);
                    return;
                }
            }
            catch (GpuMemoryException)
            {
                // The CPU keeps them.
            }
            Attach();
            _table.Overwrite();
        }
        source.CopyTo(_values);
    }

    /// <summary>Copy the newest values without keeping them in CPU memory.</summary>
    public void CopyTo(Span<T> target)
    {
        if (target.Length < Length) throw new ArgumentException("The target is too short.", nameof(target));
        target = target[..Length];
        lock (Gpu.Gate)
        {
            if (_table.TryCopy(MemoryMarshal.AsBytes(target)))
            {
                _table.CheckOrigin();
                GC.KeepAlive(this);
                return;
            }
        }
        Values.CopyTo(target);
    }

    /// <summary>Copy all values to another array of the same length. They stay on the graphics adapter if they are there.</summary>
    public void CopyTo(GpuArray<T> target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (target.Length != Length) throw new ArgumentException("The arrays differ in length.", nameof(target));
        lock (Gpu.Gate)
        {
            if (!_table.TryCopy(target._table))
            {
                Attach();
                target.Attach();
                _table.CopyTo(target._table);
            }
            GC.KeepAlive(this);
            GC.KeepAlive(target);
        }
    }

    /// <summary>Set all values to zero.</summary>
    public void Clear()
    {
        lock (Gpu.Gate) _table.Clear();
        GC.KeepAlive(this);
    }

    internal void Attach()
    {
        if (_values != null) return;
        // Pinned, so that the storage can keep its address.
        _values = GC.AllocateUninitializedArray<T>(Length, true);
        _table.Attach((byte*)Marshal.UnsafeAddrOfPinnedArrayElement(_values, 0));
    }

    internal void MakeCpuSums()
    {
        Attach();
        _table.MakeCpuSums();
    }

    private void Open()
    {
        lock (Gpu.Gate)
        {
            if (_table.IsOpen) return;
            Attach();
            _table.Open();
            _table.CheckOrigin();
        }
    }

    public void Dispose()
    {
        lock (Gpu.Gate) _table.Release();
        GC.SuppressFinalize(this);
    }
}
