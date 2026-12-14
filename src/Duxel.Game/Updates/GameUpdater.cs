using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace Duxel.Game;

public sealed record GameUpdateResult(string Version, bool Launched, string Status, long DownloadedBytes, long ReusedBytes);
public sealed record GameUpdateProgress(string Version, long ReadyBytes, long TotalBytes);

/// <summary>Checks a pinned channel, reuses matching blocks, then boots a verified side-by-side copy.
/// The caller returns true only when the child has started drawing, or false after it has exited.</summary>
public sealed class GameUpdater(string app, GameRelease current, string originalFolder, string cache, HttpClient http)
{
    private const string Active = "active.dgu", Previous = "previous.dgu";
    private long _downloaded, _reused;
    private sealed record Package(ReleaseIndex Index, byte[] Signed)
    {
        internal Version Number => GameRelease.Number(Index.Version);
        internal string Id => ReleaseIndex.Hash(Signed.AsSpan(ReleaseIndex.SignatureSize));
    }

    public async Task<GameUpdateResult> RunAsync(Func<string, CancellationToken, Task<bool>> launch,
        Action<GameUpdateProgress>? progress = null, CancellationToken token = default)
    {
        _downloaded = _reused = 0;
        if (current.Feed == null) return Result(current.Version, false, "disabled");
        using var verifier = current.OpenVerifier();
        Version bundled = GameRelease.Number(current.Version);
        Package? active, previous;
        FileStream lease;
        try
        {
            EnsureFolder(cache);
            lease = File.Open(Path.Combine(cache, "update.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException) { return Result(current.Version, false, "busy"); }
        catch (Exception e) when (e is UnauthorizedAccessException or InvalidDataException) { return Result(current.Version, false, "read-only"); }

        using (lease)
        {
            active = Load(Active);
            previous = Load(Previous);
            var floor = bundled;
            foreach (var saved in new[] { active, previous })
                if (saved != null && saved.Number > floor) floor = saved.Number;

            string status = "current";
            Package? offered = null;
            try
            {
                var signed = await ReceiveAsync(ReleaseIndex.Current, ReleaseIndex.MaximumBytes, 3, token).ConfigureAwait(false);
                offered = new(ReleaseIndex.Verify(app, verifier, signed), signed);
            }
            catch (Exception e) when (Recoverable(e) && !token.IsCancellationRequested)
            {
                status = e is InvalidDataException or CryptographicException or JsonException ? "rejected" : "offline";
            }
            token.ThrowIfCancellationRequested();
            if (offered != null && offered.Number > bundled &&
                (offered.Number > floor || (offered.Number == floor && offered.Id == active?.Id)))
            {
                bool isNew = offered.Number > floor;
                try
                {
                    if (!Valid(offered))
                    {
                        await InstallAsync(offered, active, progress, token).ConfigureAwait(false);
                        if (!Valid(offered)) throw new InvalidDataException("Incomplete update.");
                    }
                    if (await launch(Executable(offered), token).ConfigureAwait(false))
                    {
                        // Never start a second instance after the first has signalled readiness.
                        if (isNew)
                        {
                            try
                            {
                                if (active != null && Valid(active)) Save(Previous, active);
                                Save(Active, offered);
                                if (previous != null && previous.Id != Load(Previous)?.Id)
                                    Retire(previous, Folder(previous));
                            }
                            catch (Exception e) when (Recoverable(e)) { return Result(offered.Index.Version, true, "cache-error"); }
                        }
                        return Result(offered.Index.Version, true, isNew ? "updated" : "cached");
                    }
                    status = "startup-failed";
                }
                catch (Exception e) when (Recoverable(e) && !token.IsCancellationRequested) { status = "update-failed"; }
            }
            foreach (var saved in new[] { active, previous })
            {
                token.ThrowIfCancellationRequested();
                if (saved == null || saved.Number <= bundled || saved.Id == offered?.Id) continue;
                try
                {
                    if (!Valid(saved)) { status = "cache-invalid"; continue; }
                    if (await launch(Executable(saved), token).ConfigureAwait(false))
                        return Result(saved.Index.Version, true, status == "current" ? "cached" : status);
                    status = "startup-failed";
                }
                catch (Exception e) when (Recoverable(e) && !token.IsCancellationRequested) { status = "cache-invalid"; }
            }
            token.ThrowIfCancellationRequested();
            return Result(current.Version, false, status);
        }

        Package? Load(string name)
        {
            try
            {
                string path = Path.Combine(cache, name);
                if (!File.Exists(path) || new FileInfo(path).Length > ReleaseIndex.MaximumBytes) return null;
                var data = File.ReadAllBytes(path);
                return new(ReleaseIndex.Verify(app, verifier, data), data);
            }
            catch (Exception e) when (Recoverable(e)) { return null; }
        }
    }

    private static bool Recoverable(Exception e) => e is IOException or UnauthorizedAccessException or InvalidDataException
        or HttpRequestException or JsonException or CryptographicException or OperationCanceledException or System.ComponentModel.Win32Exception;
    private GameUpdateResult Result(string version, bool launched, string status) => new(version, launched, status, _downloaded, _reused);
    private string Folder(Package package) => Path.Combine(cache, package.Id);
    private string Executable(Package package) => Path.Combine(Folder(package), app + ".exe");

    private void Save(string name, Package package)
    {
        string path = Path.Combine(cache, name);
        string temp = path + "." + Guid.NewGuid().ToString("N");
        using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
        {
            file.Write(package.Signed);
            file.Flush(true);
        }
        File.Move(temp, path, true);
    }

    private static void EnsureFolder(string path)
    {
        if ((Directory.CreateDirectory(path).Attributes & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("An update directory cannot be a link.");
    }

    private bool Valid(Package package)
    {
        string folder = Folder(package);
        if (!Directory.Exists(folder) || (File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0) return false;
        var expected = package.Index.Files.ToDictionary(f => f.Path, StringComparer.OrdinalIgnoreCase);
        var dirs = new Stack<string>();
        dirs.Push(folder);
        while (dirs.TryPop(out string? dir))
        {
            foreach (string path in Directory.EnumerateFileSystemEntries(dir))
            {
                var attributes = File.GetAttributes(path);
                if ((attributes & FileAttributes.ReparsePoint) != 0) return false;
                if ((attributes & FileAttributes.Directory) != 0) { dirs.Push(path); continue; }
                string name = Path.GetRelativePath(folder, path).Replace(Path.DirectorySeparatorChar, '/');
                if (!expected.Remove(name, out var item)) return false;
                using var file = File.OpenRead(path);
                if (file.Length != item.Length || !SHA256.HashData(file).AsSpan().SequenceEqual(Convert.FromHexString(item.Digest)))
                    return false;
            }
        }
        return expected.Count == 0;
    }

    // Only touch files named by this signed manifest, never unexpected files or player data.
    private static void Retire(Package package, string folder)
    {
        if (!Directory.Exists(folder) || (File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0) return;
        HashSet<string> folders = [folder];
        foreach (var item in package.Index.Files)
        {
            var path = Path.Combine(folder, item.Path);
            for (string? dir = Path.GetDirectoryName(path); dir != null && dir != folder; dir = Path.GetDirectoryName(dir))
            {
                if (!Directory.Exists(dir)) continue;
                if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0) return;
                folders.Add(dir);
            }
            if (File.Exists(path)) File.Delete(path);
        }
        foreach (string dir in folders.OrderByDescending(p => p.Length))
            if (!Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
    }

    private async Task InstallAsync(Package next, Package? active, Action<GameUpdateProgress>? progress, CancellationToken token)
    {
        long total = next.Index.Files.Sum(f => f.Length);
        void Report() => progress?.Invoke(new(next.Index.Version, _reused + _downloaded, total));
        Report();
        string stage = Path.Combine(cache, ".stage-" + Guid.NewGuid().ToString("N"));
        EnsureFolder(stage);
        byte[] buffer = new byte[ReleaseIndex.BlockSize];
        try
        {
            foreach (var item in next.Index.Files)
            {
                string path = Path.Combine(stage, item.Path);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                using var old = active == null ? null : Source(Folder(active), item.Path);
                using var original = Source(originalFolder, item.Path);
                foreach (string digest in item.Blocks)
                {
                    token.ThrowIfCancellationRequested();
                    long offset = output.Position;
                    int size = (int)Math.Min(buffer.Length, item.Length - offset);
                    if (Match(old) || Match(original)) _reused += size;
                    else
                    {
                        byte[] compressed = await ReceiveAsync("blocks/" + digest + ".br", size + 65536, 15, token).ConfigureAwait(false);
                        if (!BrotliDecoder.TryDecompress(compressed, buffer.AsSpan(0, size), out int count) ||
                            count != size || ReleaseIndex.Hash(buffer.AsSpan(0, size)) != digest)
                            throw new InvalidDataException("Invalid game block.");
                        _downloaded += size;
                    }
                    output.Write(buffer, 0, size);
                    Report();

                    bool Match(FileStream? source)
                    {
                        if (source == null || source.Length < offset + size) return false;
                        source.Position = offset;
                        source.ReadExactly(buffer, 0, size);
                        return ReleaseIndex.Hash(buffer.AsSpan(0, size)) == digest;
                    }
                }
                output.Flush(true);
            }
            token.ThrowIfCancellationRequested();
            Retire(next, Folder(next));
            Directory.Move(stage, Folder(next));
        }
        finally { Retire(next, stage); }

        static FileStream? Source(string root, string relative)
        {
            string path = Path.Combine(root, relative);
            return File.Exists(path) ? File.OpenRead(path) : null;
        }
    }

    private async Task<byte[]> ReceiveAsync(string name, int limit, int seconds, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(seconds));
        var address = new Uri(new Uri(current.Feed!), name);
        using var response = await http.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > limit) throw new InvalidDataException("Game update too large.");
        using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        int capacity = response.Content.Headers.ContentLength is long known ? (int)known + 1 : limit + 1;
        byte[] data = new byte[capacity];
        int read = await stream.ReadAtLeastAsync(data, capacity, false, timeout.Token).ConfigureAwait(false);
        if (read > limit || (response.Content.Headers.ContentLength is long expected && read != expected))
            throw new InvalidDataException("Invalid update response length.");
        return data[..read];
    }
}
