using System.Text;
using RocksDbSharp;

namespace Duxel.Game.Server;

/// <summary>One local RocksDB store owned by the server. Operations run synchronously inside the supplied callback.</summary>
public sealed partial class GameDatabase : IDisposable
{
    private static readonly byte[] Identity = [0, 1];
    private readonly RocksDb _store;
    private readonly WriteOptions _durable = new WriteOptions().SetSync(true);
    private readonly ReaderWriterLockSlim _lifetime = new();
    private readonly Lock[] _stripes = Enumerable.Range(0, 256).Select(_ => new Lock()).ToArray();
    private readonly string _identity;
    private readonly string _directory;
    private bool _disposed;

    // Never infer a new, empty world from a missing directory during a normal start.
    public static GameDatabase Open(string directory, string instance, string game, bool create = false) =>
        new(Path.GetFullPath(directory), instance, game, create);

    internal static void ValidateName(string name)
    {
        if (name.Length is 0 or > 40 || !name.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-'))
            throw new ArgumentException("Use 1 to 40 lowercase letters, digits or hyphens for an instance or game name.");
    }

    private GameDatabase(string directory, string instance, string game, bool create)
    {
        ValidateName(instance);
        ValidateName(game);
        _directory = directory;
        _identity = $"duxel-game/1/{instance}/{game}";
        if (create)
        {
            if (Directory.CreateDirectory(directory).EnumerateFileSystemInfos().Any())
                throw new IOException("A new database needs an empty directory.");
        }
        else if (!File.Exists(Path.Combine(directory, "CURRENT")))
            throw new InvalidDataException("Missing game database. Initialize a new instance or restore an existing backup.");

        var options = Options(create);
        _store = RocksDb.Open(options, directory);
        try
        {
            if (create) _store.Put(Identity, Encoding.UTF8.GetBytes(_identity), writeOptions: _durable);
            VerifyIdentity(_store, _identity);
            CheckMapFiles(_store, directory, verifyPages: false);
        }
        catch { _store.Dispose(); throw; }
    }

    private static DbOptions Options(bool create) => new DbOptions()
        .SetCreateIfMissing(create).SetParanoidChecks(true)
        .SetWalRecoveryMode(Recovery.TolerateCorruptedTailRecords)
        .SetWriteBufferSize(8 * 1024 * 1024).SetMaxWriteBufferNumber(3)
        .SetMaxOpenFiles(128).SetKeepLogFileNum(3).SetMaxLogFileSize(512 * 1024)
        .SetInfoLogLevel(InfoLogLevel.Warn).SetCompression(Compression.Lz4);

    private static void VerifyIdentity(RocksDb store, string expected)
    {
        if (store.Get(Identity) is not { } value || !value.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(expected)))
            throw new InvalidDataException("This database belongs to a different game or server instance.");
    }

    /// <summary>Read a consistent snapshot. The view and its iterator spans expire at the end of their callbacks.</summary>
    public T Read<T>(Func<GameDataView,T> read)
    {
        _lifetime.EnterReadLock();
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            using var snapshot = _store.CreateSnapshot();
            var view = new GameDataView(_store, snapshot, _directory);
            try { return read(view); }
            finally { view.Close(); }
        }
        finally { EndOperation(); }
    }

    /// <summary>
    /// Use the same partition for operations that can conflict (e.g. a plot ID). Independent partitions
    /// prepare in parallel. The callback sees its own changes. An exception discards every staged write.
    /// </summary>
    public T Update<T>(long partition, Func<GameDataUpdate,T> update)
    {
        _lifetime.EnterReadLock();
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            lock (_stripes[partition.GetHashCode() & 255])
            {
                using var snapshot = _store.CreateSnapshot();
                using var batch = new WriteBatchWithIndex(0, true);
                var view = new GameDataUpdate(_store, snapshot, _directory, batch, partition);
                try
                {
                    T result = update(view);
                    if (view.Modified)
                    {
                        var obsolete = view.FlushPages();
                        _store.Write(batch, _durable);
                        if (obsolete != null) _retired.Enqueue(obsolete);
                    }
                    return result;
                }
                finally { view.Close(); }
            }
        }
        finally { EndOperation(); }
    }

    public void Dispose()
    {
        _lifetime.EnterWriteLock();
        try
        {
            if (_disposed) return;
            _disposed = true;
            DrainRetired();
            // Fold the WAL into compressed tables on graceful shutdown. Crash recovery still uses the WAL.
            try { _store.Flush(new FlushOptions().SetWaitForFlush(true)); }
            finally { _store.Dispose(); }
        }
        finally { _lifetime.ExitWriteLock(); }
    }
}

/// <summary>Return false to stop scanning. Copy spans before keeping them past this call.</summary>
public delegate bool GameDataVisitor(ReadOnlySpan<byte> key, ReadOnlySpan<byte> value);

public partial class GameDataView
{
    private readonly RocksDb _store;
    private readonly ReadOptions _options;
    private readonly WriteBatchWithIndex? _changes;
    private int _thread = Environment.CurrentManagedThreadId;
    private bool _scanning;
    // Without staged changes the snapshot is fixed, so every scan can seek the same iterator.
    private Iterator? _iterator;

    internal GameDataView(RocksDb store, Snapshot snapshot, string directory, WriteBatchWithIndex? changes = null)
    {
        _directory = directory;
        _store = store;
        _options = new ReadOptions().SetSnapshot(snapshot).SetVerifyChecksums(true);
        _changes = changes;
    }

    internal void Close()
    {
        _thread = -1;
        try { CloseReader(); }
        finally
        {
            _iterator?.Dispose();
            _iterator = null;
        }
    }

    internal void Check(ReadOnlySpan<byte> key, bool mutate = false)
    {
        CheckAccess(mutate);
        if (key.IsEmpty || key[0] == 0) throw new ArgumentException("Empty keys and the zero prefix belong to the host.");
    }

    internal void CheckAccess(bool mutate = false)
    {
        if (_thread != Environment.CurrentManagedThreadId) throw new InvalidOperationException("The data view is outside its callback.");
        if (mutate && _scanning) throw new InvalidOperationException("Finish the scan before changing a key.");
    }

    public byte[]? Get(byte[] key)
    {
        Check(key);
        return Lookup(key);
    }

    internal byte[]? Committed(byte[] key) => _store.Get(key, null, _options);

    internal byte[]? Lookup(byte[] key)
    {
        return _changes == null ? _store.Get(key, null, _options) : _changes.Get(_store, key, null, _options);
    }

    /// <summary>Visit keys in unsigned byte order, starting at the optional inclusive lower bound.</summary>
    public void Scan(byte[] prefix, GameDataVisitor consume, byte[]? start = null)
    {
        Check(prefix);
        Visit(prefix, consume, start);
    }

    internal void Visit(byte[] prefix, GameDataVisitor consume, byte[]? start = null)
    {
        if (start != null && !start.AsSpan().StartsWith(prefix)) throw new ArgumentException("The start key must have the requested prefix.");
        if (_scanning) throw new InvalidOperationException("Nested scans require a separate view.");
        _scanning = true;
        try
        {
            if (_changes == null)
            {
                Walk(_iterator ??= _store.NewIterator(null, _options));
                return;
            }
            using var source = _store.NewIterator(null, _options);
            // The binding transfers ownership of the base iterator to the indexed batch iterator.
            using var overlay = _changes.NewIterator(source);
            Walk(overlay);
        }
        finally { _scanning = false; }

        void Walk(Iterator iterator)
        {
            for (iterator.Seek(start ?? prefix); iterator.Valid(); iterator.Next())
            {
                var key = iterator.GetKeySpan();
                if (!key.StartsWith(prefix) || !consume(key, iterator.GetValueSpan())) break;
            }
            Native.Instance.rocksdb_iter_get_error(iterator.Handle);
        }
    }
}

public sealed partial class GameDataUpdate : GameDataView
{
    private readonly WriteBatchWithIndex _changes;
    internal bool Modified { get; private set; }

    internal GameDataUpdate(RocksDb store, Snapshot snapshot, string directory, WriteBatchWithIndex changes, long partition)
        : base(store, snapshot, directory, changes)
    {
        _partition = partition;
        _changes = changes;
    }

    public void Put(byte[] key, byte[] value)
    {
        Check(key, mutate: true);
        ArgumentNullException.ThrowIfNull(value);
        _changes.Put(key, value);
        Modified = true;
    }

    public void Delete(byte[] key)
    {
        Check(key, mutate: true);
        _changes.Delete(key);
        Modified = true;
    }
}
