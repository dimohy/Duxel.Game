using System.Buffers;
using System.Collections.Concurrent;
using System.IO.Hashing;
using Microsoft.Win32.SafeHandles;
using RocksDbSharp;
using static System.Buffers.Binary.BinaryPrimitives;

namespace Duxel.Game.Server;

/// <summary>PageCount includes empty revision markers. LiveBytes counts only the current payloads.</summary>
public readonly record struct GameMapStorage(long CommittedBytes, long LiveBytes, int PageCount);
public readonly record struct GameMapPage(int Slot, int Revision, byte[] Data);

// The index lives in RocksDB's reserved namespace. Only page payloads go into the region file.
// Integer keys are big endian so ordered iteration can seek directly to the first requested slot.
internal readonly record struct MapRegion(int Generation, long End, long Live, int Count)
{
    internal static readonly byte[] Prefix = [0, 2];
    internal static byte[] Key(long region, bool pages = false, int? slot = null)
    {
        var key = new byte[slot == null ? 10 : 14];
        key[1] = pages ? (byte)3 : (byte)2;
        WriteInt64BigEndian(key.AsSpan(2), region);
        if (slot.HasValue) WriteInt32BigEndian(key.AsSpan(10), slot.Value);
        return key;
    }

    internal string PathIn(string directory, long region) => Path.Combine(directory, $"map-{region:X16}-{Generation:X8}.dgm");

    internal byte[] Encode()
    {
        byte[] bytes = new byte[24];
        WriteInt32LittleEndian(bytes, Generation);
        WriteInt64LittleEndian(bytes.AsSpan(4), End);
        WriteInt64LittleEndian(bytes.AsSpan(12), Live);
        WriteInt32LittleEndian(bytes.AsSpan(20), Count);
        return bytes;
    }

    internal static MapRegion Decode(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length != 24) throw new InvalidDataException("Invalid region descriptor.");
        var m = new MapRegion(ReadInt32LittleEndian(bytes), ReadInt64LittleEndian(bytes[4..]),
            ReadInt64LittleEndian(bytes[12..]), ReadInt32LittleEndian(bytes[20..]));
        if (m.Generation < 0 || m.Count <= 0 || m.Live < 0 || m.End < m.Live)
            throw new InvalidDataException("Inconsistent map region.");
        return m;
    }
}

internal readonly record struct MapLocation(int Revision, long Offset, int Length, ulong Digest)
{
    internal const int MaxSize = 16 * 1024 * 1024;

    internal byte[] Encode()
    {
        byte[] bytes = new byte[24];
        WriteInt32LittleEndian(bytes, Revision);
        WriteInt64LittleEndian(bytes.AsSpan(4), Offset);
        WriteInt32LittleEndian(bytes.AsSpan(12), Length);
        WriteUInt64LittleEndian(bytes.AsSpan(16), Digest);
        return bytes;
    }

    internal static MapLocation Decode(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length != 24) throw new InvalidDataException("Invalid map page descriptor.");
        var p = new MapLocation(ReadInt32LittleEndian(bytes), ReadInt64LittleEndian(bytes[4..]),
            ReadInt32LittleEndian(bytes[12..]), ReadUInt64LittleEndian(bytes[16..]));
        if (p.Revision <= 0 || p.Offset < 0 || p.Length is < 0 or > MaxSize)
            throw new InvalidDataException("Inconsistent map page.");
        return p;
    }
}

public partial class GameDataView
{
    internal readonly string _directory;
    private SafeFileHandle? _reader;
    private long? _lastRegion;
    private MapRegion _header;
    internal Dictionary<int, byte[]>? Pending;
    internal long _partition;
    private const int Window = 16384;
    private byte[]? _buffer;
    private long _windowStart = -1;

    private void CloseReader()
    {
        _reader?.Dispose();
        _reader = null;
        if (_buffer == null) return;
        ArrayPool<byte>.Shared.Return(_buffer);
        _buffer = null;
        _windowStart = -1;
    }

    internal MapRegion Region(long region)
    {
        if (_lastRegion != region)
        {
            var descriptor = Lookup(MapRegion.Key(region));
            _header = descriptor == null ? default : MapRegion.Decode(descriptor);
            CloseReader();
            _lastRegion = region;
        }
        return _header;
    }

    public GameMapStorage MapStorage(long region)
    {
        CheckAccess();
        var header = Region(region);
        return new(header.End, header.Live, header.Count);
    }

    public GameMapPage? GetPage(long region, int slot)
    {
        CheckAccess();
        ArgumentOutOfRangeException.ThrowIfNegative(slot);
        var bytes = Lookup(MapRegion.Key(region, true, slot));
        return bytes == null ? null : ReadPage(region, slot, MapLocation.Decode(bytes));
    }

    /// <summary>Filter slot and revision before disk I/O. The range is inclusive.
    /// A full read skips empty pages. A delta includes their deletion markers.</summary>
    public void ScanPages(long region, int first, int last, int since, Func<GameMapPage, bool> consume,
        Func<int, bool>? include = null)
    {
        CheckAccess();
        ArgumentOutOfRangeException.ThrowIfNegative(first);
        ArgumentOutOfRangeException.ThrowIfLessThan(last, first);
        ArgumentOutOfRangeException.ThrowIfNegative(since);
        Visit(MapRegion.Key(region, true), (key, bytes) =>
        {
            int slot = Slot(key);
            if (slot > last) return false;
            var location = MapLocation.Decode(bytes);
            if (location.Revision <= since || (since == 0 && location.Length == 0) || include?.Invoke(slot) == false) return true;
            return consume(ReadPage(region, slot, location, prefetch: since == 0 && include == null));
        }, MapRegion.Key(region, true, first));
    }

    internal static int Slot(ReadOnlySpan<byte> key) =>
        key.Length == 14 && key[10] < 128 ? ReadInt32BigEndian(key[10..]) : throw new InvalidDataException("Invalid page key.");

    internal GameMapPage ReadPage(long region, int slot, MapLocation location, bool prefetch = false)
    {
        if (region == _partition && Pending != null && Pending.TryGetValue(slot, out var staged))
            return new(slot, location.Revision, (byte[])staged.Clone());
        var header = Region(region);
        if (header.Count == 0 || location.Offset > header.End - location.Length)
            throw new InvalidDataException($"Page {region}/{slot} points outside its region.");
        var bytes = new byte[location.Length];
        if (bytes.Length != 0)
        {
            _reader ??= File.OpenHandle(header.PathIn(_directory, region), FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, FileOptions.RandomAccess);
            // Coalesce small payloads during full scans. Point reads, deltas and bounded queries stay exact.
            long start = location.Offset & ~(Window - 1L);
            int index = (int)(location.Offset - start);
            if (prefetch && index + bytes.Length <= Window)
            {
                _buffer ??= ArrayPool<byte>.Shared.Rent(Window);
                if (start != _windowStart)
                {
                    _windowStart = -1;
                    ReadExactly(_reader, start, _buffer.AsSpan(0, (int)Math.Min(Window, header.End - start)));
                    _windowStart = start;
                }
                _buffer.AsSpan(index, bytes.Length).CopyTo(bytes);
            }
            else ReadExactly(_reader, location.Offset, bytes);
        }
        if (XxHash3.HashToUInt64(bytes) != location.Digest)
            throw new InvalidDataException($"Damaged map page {region}/{slot}.");
        return new(slot, location.Revision, bytes);

        static void ReadExactly(SafeFileHandle file, long offset, Span<byte> target)
        {
            while (!target.IsEmpty)
            {
                int read = RandomAccess.Read(file, target, offset);
                if (read == 0) throw new InvalidDataException("Truncated map page.");
                target = target[read..];
                offset += read;
            }
        }
    }
}

public sealed partial class GameDataUpdate
{
    /// <summary>Stage a single encoded region page in this partition. Use an empty payload for a deletion.</summary>
    public void PutPage(int slot, int revision, ReadOnlySpan<byte> data)
    {
        CheckAccess(true);
        ArgumentOutOfRangeException.ThrowIfNegative(slot);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(revision);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(data.Length, MapLocation.MaxSize);
        byte[] key = MapRegion.Key(_partition, true, slot);
        if (Lookup(key) is { } existing && revision < MapLocation.Decode(existing).Revision)
            throw new ArgumentOutOfRangeException(nameof(revision), "Cannot publish an older page.");
        (Pending ??= [])[slot] = data.ToArray();
        _changes.Put(key, new MapLocation(revision, 0, data.Length, XxHash3.HashToUInt64(data)).Encode());
        Modified = true;
    }

    // Write only after the callback succeeds. A crashed write can leave a tail, but the synced
    // index can only refer to bytes already flushed. Compaction builds a different generation.
    internal string? FlushPages()
    {
        if (Pending == null) return null;
        long id = _partition;
        var previous = Region(id);
        long live = previous.Live;
        int count = previous.Count;
        long end = previous.End;
        foreach (var (slot, data) in Pending)
        {
            if (Committed(MapRegion.Key(id, true, slot)) is { } old) live -= MapLocation.Decode(old).Length;
            else count = checked(count + 1);
            live = checked(live + data.Length);
            end = checked(end + data.Length);
        }
        bool compact = end - live > Math.Max(256 * 1024, live);
        var header = new MapRegion(compact ? checked(previous.Generation + 1) : previous.Generation,
            compact ? live : end, live, count);
        string path = header.PathIn(_directory, id);
        using var file = new FileStream(path, compact || previous.Count == 0 ? FileMode.Create : FileMode.Open,
            FileAccess.Write, FileShare.ReadWrite | FileShare.Delete,
            compact ? 65536 : Pending.Count == 1 ? 1 : (int)Math.Min(65536, end - previous.End));
        if (!compact)
        {
            if (file.Length < previous.End) throw new InvalidDataException("The map region has been truncated.");
            if (file.Length > previous.End) file.SetLength(previous.End);
            file.Position = previous.End;
            foreach (var (slot, data) in Pending)
            {
                byte[] key = MapRegion.Key(id, true, slot);
                Append(key, MapLocation.Decode(Lookup(key)!), data);
            }
        }
        else
        {
            List<(int Slot, MapLocation Location)> pages = new(count);
            Visit(MapRegion.Key(id, true), (key, value) => { pages.Add((Slot(key), MapLocation.Decode(value))); return true; });
            if (pages.Count != count) throw new InvalidDataException("Invalid map index during compaction.");
            foreach (var (slot, location) in pages)
                Append(MapRegion.Key(id, true, slot), location, ReadPage(id, slot, location, prefetch: true).Data);
        }
        if (file.Position != header.End) throw new InvalidDataException("Map byte count mismatch.");
        file.Flush(flushToDisk: true);
        _changes.Put(MapRegion.Key(id), header.Encode());
        return compact ? previous.PathIn(_directory, id) : null;

        void Append(byte[] key, MapLocation location, byte[] data)
        {
            long offset = file.Position;
            file.Write(data);
            _changes.Put(key, (location with { Offset = offset }).Encode());
        }
    }
}

public sealed partial class GameDatabase
{
    private readonly ConcurrentQueue<string> _retired = new();

    private void EndOperation()
    {
        _lifetime.ExitReadLock();
        if (_retired.IsEmpty || !_lifetime.TryEnterWriteLock(0)) return;
        try { DrainRetired(); }
        finally { _lifetime.ExitWriteLock(); }
    }

    private void DrainRetired()
    {
        while (_retired.TryDequeue(out string? name))
        {
            try { File.Delete(name); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                System.Diagnostics.Trace.TraceWarning($"Cannot remove a retired map generation: {e.Message}");
                _retired.Enqueue(name);
                break;
            }
        }
    }

    private static List<(string Path, long Bytes)> CheckMapFiles(RocksDb store, string directory, bool verifyPages)
    {
        using var snapshot = store.CreateSnapshot();
        var view = new GameDataView(store, snapshot, directory);
        List<(long Id, MapRegion Header)> regions = [];
        List<(string, long)> files = [];
        try
        {
            view.Visit(MapRegion.Prefix, (key, value) =>
            {
                if (key.Length != 10) throw new InvalidDataException("Invalid region key.");
                regions.Add((ReadInt64BigEndian(key[2..]), MapRegion.Decode(value)));
                return true;
            });
            long pages = 0;
            foreach (var (id, region) in regions)
            {
                string path = region.PathIn(directory, id);
                if (!File.Exists(path) || new FileInfo(path).Length < region.End)
                    throw new InvalidDataException($"Incomplete map region {id}.");
                files.Add((path, region.End));
                if (!verifyPages) continue;
                long bytes = 0;
                int count = 0;
                view.Visit(MapRegion.Key(id, true), (key, value) =>
                {
                    bytes += view.ReadPage(id, GameDataView.Slot(key), MapLocation.Decode(value), prefetch: true).Data.Length;
                    count++;
                    return true;
                });
                if (count != region.Count || bytes != region.Live) throw new InvalidDataException("Incorrect map totals.");
                pages += count;
            }
            if (verifyPages)
            {
                view.Visit([0, 3], (_, _) => { pages--; return true; });
                if (pages != 0) throw new InvalidDataException("Orphaned map entries.");
            }
            return files;
        }
        finally { view.Close(); }
    }
}
