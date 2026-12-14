using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using RocksDbSharp;

namespace Duxel.Game.Server;

public sealed partial class GameDatabase
{
    private sealed record Manifest(string Identity, SortedDictionary<string, string> Digests);
    private const string Index = "duxel-backup.json";

    /// <summary>Create a standalone, checksummed archive from a consistent live checkpoint.</summary>
    public void Backup(string filename)
    {
        string full = Path.GetFullPath(filename);
        if (File.Exists(full)) throw new IOException("A backup already exists at the supplied path.");
        string temp = NewStage(full);
        _lifetime.EnterReadLock();
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            string checkpoint = Path.Combine(temp, "checkpoint");
            using (var snapshot = _store.Checkpoint()) snapshot.Save(checkpoint, 0);

            // Open the checkpoint, not the changing live index. Concurrent writers may append;
            // the lifetime lease pins all generations until their committed prefixes are copied.
            var tables = Directory.GetFiles(checkpoint).Order(StringComparer.Ordinal).ToArray();
            List<(string Path, long Bytes)> regions;
            using (var metadata = RocksDb.OpenReadOnly(Options(false), checkpoint, false))
            {
                VerifyIdentity(metadata, _identity);
                regions = CheckMapFiles(metadata, _directory, verifyPages: true);
            }
            string zip = Path.Combine(temp, "backup.zip");
            var manifest = new Manifest(_identity, new(StringComparer.Ordinal));
            using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
            {
                foreach (string file in tables) Add(file, new FileInfo(file).Length);
                foreach (var region in regions) Add(region.Path, region.Bytes);
                using var index = archive.CreateEntry(Index).Open();
                JsonSerializer.Serialize(index, manifest);

                void Add(string file, long length)
                {
                    string name = Path.GetFileName(file);
                    using var source = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var target = archive.CreateEntry(name, CompressionLevel.NoCompression).Open();
                    manifest.Digests.Add(name, CopyAndHash(source, target, length));
                }
            }
            File.Move(zip, full, overwrite: false);
        }
        finally
        {
            EndOperation();
            Directory.Delete(temp, recursive: true);
        }
    }

    /// <summary>Validate and restore to a new directory. Never overwrite an existing instance.</summary>
    public static void Restore(string filename, string directory, string instance, string game)
    {
        ValidateName(instance);
        ValidateName(game);
        string identity = $"duxel-game/1/{instance}/{game}";
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        if (Directory.Exists(full) || File.Exists(full)) throw new IOException("Restore needs a new destination.");
        using var archive = ZipFile.OpenRead(filename);
        var entry = archive.GetEntry(Index) ?? throw new InvalidDataException("Missing backup index.");
        Manifest manifest;
        using (var source = entry.Open())
            manifest = JsonSerializer.Deserialize<Manifest>(source) ?? throw new InvalidDataException("Invalid backup.");
        if (manifest.Identity != identity || manifest.Digests == null ||
            !manifest.Digests.ContainsKey("CURRENT") || manifest.Digests.Count + 1 != archive.Entries.Count)
            throw new InvalidDataException("Wrong instance or incomplete backup.");

        string temp = NewStage(full);
        bool installed = false;
        try
        {
            foreach (var (name, expected) in manifest.Digests)
            {
                if (name is "" or "." or ".." or Index || name.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_' or '.')))
                    throw new InvalidDataException("Invalid file name in checkpoint.");
                var file = archive.GetEntry(name) ?? throw new InvalidDataException($"Missing {name}.");
                using var source = file.Open();
                using var output = new FileStream(Path.Combine(temp, name), FileMode.CreateNew, FileAccess.Write);
                if (!StringComparer.Ordinal.Equals(expected, CopyAndHash(source, output, file.Length)))
                    throw new InvalidDataException($"Backup digest mismatch for {name}.");
                output.Flush(flushToDisk: true);
            }
            using (var store = RocksDb.OpenReadOnly(Options(false), temp, false))
            {
                VerifyIdentity(store, identity);
                var files = CheckMapFiles(store, temp, verifyPages: true);
                if (files.Count != Directory.EnumerateFiles(temp, "*.dgm").Count() ||
                    files.Any(f => new FileInfo(f.Path).Length != f.Bytes))
                    throw new InvalidDataException("Unexpected map file or trailing bytes in archive.");
            }
            Directory.Move(temp, full);
            installed = true;
        }
        finally { if (!installed) Directory.Delete(temp, recursive: true); }
    }

    private static string NewStage(string destination)
    {
        string parent = Path.GetDirectoryName(destination) ?? throw new ArgumentException("Choose a path below the drive root.");
        return Directory.CreateDirectory(Path.Combine(parent, $".duxel-{Guid.NewGuid():N}")).FullName;
    }

    private static string CopyAndHash(Stream input, Stream output, long length)
    {
        using var sha = SHA256.Create();
        using var hashing = new CryptoStream(output, sha, CryptoStreamMode.Write, leaveOpen: true);
        byte[] buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(65536);
        try
        {
            while (length != 0)
            {
                int size = (int)Math.Min(buffer.Length, length);
                input.ReadExactly(buffer, 0, size);
                hashing.Write(buffer, 0, size);
                length -= size;
            }
        }
        finally { System.Buffers.ArrayPool<byte>.Shared.Return(buffer); }
        hashing.FlushFinalBlock();
        return Convert.ToHexString(sha.Hash!);
    }
}
