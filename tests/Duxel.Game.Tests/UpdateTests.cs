using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Duxel.Game;

internal static partial class Program
{
    private sealed class TestFeed : HttpMessageHandler
    {
        public string? DirectoryPath;
        public bool CorruptBlock;
        public int Blocks;
        public byte[]? Index;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (DirectoryPath == null) throw new HttpRequestException("Disconnected");
            if (request.RequestUri is not { Scheme: "https", Host: "update.example" } uri)
                throw new InvalidOperationException("Wrong origin");
            string path = uri.AbsolutePath.TrimStart('/');
            byte[] bytes = path == "current.dgu" && Index != null ? Index : File.ReadAllBytes(Path.Combine(DirectoryPath, path));
            if (path.StartsWith("blocks/"))
            {
                Blocks++;
                if (CorruptBlock) bytes[^1] ^= 1;
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) });
        }
    }

    private static async Task UpdateTests(string root)
    {
        if (Directory.Exists(root)) throw new IOException("Use a fresh update test directory.");
        string original = Directory.CreateDirectory(Path.Combine(root, "bundle")).FullName;
        string cache = Path.Combine(root, "profile", "updates", "win-x64");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetDirectoryName(cache))!);
        string marker = Path.Combine(root, "profile", "player.bin");
        File.WriteAllText(marker, "preserve progress");
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        GameRelease Release(int minor) => new($"1.{minor}.0", "https://update.example/",
            Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()));
        byte[] Metadata(int minor) => JsonSerializer.SerializeToUtf8Bytes(Release(minor), JsonSerializerOptions.Web);
        var installed = GameRelease.Parse(Metadata(0));
        Throws<InvalidDataException>(() => GameRelease.Parse("{\"version\":\"1.0\"}"u8), "require the full version");
        Throws<InvalidDataException>(() => GameRelease.Parse("{\"version\":\"1.0.0\",\"feed\":\"http://test/\"}"u8),
            "require a pinned HTTPS channel");
        byte[] exe = new byte[1024 * 1024 + 1024];
        new Random(44).NextBytes(exe);
        byte[] font = "same font across every build"u8.ToArray();
        string Feed(int minor)
        {
            string path = Path.Combine(root, "release-" + minor);
            using (var zip = ZipFile.Open(path + ".zip", ZipArchiveMode.Create))
            {
                Add("Assets/Fonts/font.ttf", font);
                Add(GameRelease.Asset, Metadata(minor));
                exe[^1] = (byte)minor;
                Add("Game.exe", exe);
                void Add(string name, byte[] bytes)
                {
                    using var part = zip.CreateEntry("Game/" + name).Open();
                    part.Write(bytes);
                }
            }
            GameUpdateBundle.Publish("Game", path + ".zip", path, key);
            return path;
        }
        string first = Feed(0), second = Feed(1), third = Feed(2), fourth = Feed(3);
        using (var other = ECDsa.Create(ECCurve.NamedCurves.nistP256))
            Throws<InvalidDataException>(() => GameUpdateBundle.Publish("Game", first + ".zip", first + "-wrong", other),
                "refuse a mismatched signing key");
        ZipFile.ExtractToDirectory(first + ".zip", original);
        original = Path.Combine(original, "Game");
        var remote = new TestFeed { DirectoryPath = first };
        using var http = new HttpClient(remote);
        var loader = new GameUpdater("Game", installed, original, cache, http);
        var launched = new List<int>();
        var progress = new List<GameUpdateProgress>();
        int reject = -1;
        Task<bool> Launch(string file, CancellationToken token)
        {
            var revision = File.ReadAllBytes(file)[^1];
            string folder = Path.GetDirectoryName(file)!;
            Check(File.ReadAllBytes(Path.Combine(folder, "Assets/Fonts/font.ttf")).SequenceEqual(font) &&
                GameRelease.Parse(File.ReadAllBytes(Path.Combine(folder, GameRelease.Asset))) == Release(revision),
                $"activate complete 1.{revision}.0 only");
            launched.Add(revision);
            return Task.FromResult(revision != reject);
        }
        Task<GameUpdateResult> Run() { launched.Clear(); progress.Clear(); return loader.RunAsync(Launch, progress.Add); }
        Check(await Run() is { Launched: false, Status: "current" } && remote.Blocks == 0, "current build makes only one index request");
        remote.DirectoryPath = second;
        byte[] forged = File.ReadAllBytes(Path.Combine(second, "current.dgu"));
        forged[10] ^= 1;
        remote.Index = forged;
        Check(await Run() is { Launched: false, Status: "rejected" } && remote.Blocks == 0,
            "invalid signature is rejected before any payload request");
        remote.Index = null;
        using (var stop = new CancellationTokenSource())
        {
            try
            {
                await loader.RunAsync(Launch, p => { if (p.ReadyBytes > 0) stop.Cancel(); }, stop.Token);
                throw new InvalidOperationException("Ignored cancellation.");
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                Check(launched.Count == 0 && !Directory.EnumerateDirectories(cache).Any(),
                    "cancel mid-download and discard only the incomplete stage");
            }
        }
        remote.CorruptBlock = true;
        Check(await Run() is { Launched: false, Status: "update-failed" } && !File.Exists(Path.Combine(cache, "active.dgu")),
            "damaged blocks keep the bundled game selected");
        remote.CorruptBlock = false;
        remote.Blocks = 0;
        var result = await Run();
        Check(result is { Launched: true, Version: "1.1.0", Status: "updated" } && remote.Blocks == 2 &&
            result.ReusedBytes == 1024 * 1024 + font.Length && result.DownloadedBytes == 1024 + Metadata(1).Length &&
            progress[^1].ReadyBytes == progress[^1].TotalBytes && progress[0].ReadyBytes == 0,
            "reuse an unchanged asset and 1 MiB of a modified executable");
        int requests = remote.Blocks;
        Check(await Run() is { Status: "cached", Launched: true } && remote.Blocks == requests,
            "already updated game needs no block downloads");
        remote.DirectoryPath = null;
        Check(await Run() is { Launched: true, Version: "1.1.0", Status: "offline" }, "offline launch from a verified copy");
        remote.DirectoryPath = third;
        reject = 2;
        Check(await Run() is { Version: "1.1.0", Status: "startup-failed" } && launched.SequenceEqual([2, 1]),
            "early exit starts the last usable version without switching the active index");
        reject = -1;
        Check(await Run() is { Version: "1.2.0", Launched: true }, "accept a complete retry after startup failure");
        remote.DirectoryPath = second;
        Check(await Run() is { Version: "1.2.0" } && launched.SequenceEqual([2]), "an older signed feed cannot downgrade the game");
        string active = Directory.EnumerateDirectories(cache).Single(d => File.ReadAllBytes(Path.Combine(d, "Game.exe"))[^1] == 2);
        string extra = Path.Combine(active, "unlisted.dll");
        File.WriteAllText(extra, "unlisted");
        remote.DirectoryPath = null;
        Check(await Run() is { Version: "1.1.0", Status: "cache-invalid" } && launched.SequenceEqual([1]),
            "reject unexpected local files and use verified previous build");
        File.Delete(extra);
        File.WriteAllBytes(Path.Combine(active, "Game.exe"), [0, 1, 2]);
        Check(await Run() is { Version: "1.1.0" } && launched.SequenceEqual([1]), "detect content damage while offline");
        remote.DirectoryPath = third;
        Check(await Run() is { Version: "1.2.0" } && launched.SequenceEqual([2]), "repair an invalid cached build");
        remote.DirectoryPath = fourth;
        Check(await Run() is { Version: "1.3.0" } && Directory.EnumerateDirectories(cache).Count() == 2,
            "retain the two most recent successful versions");
        Check(File.ReadAllText(marker) == "preserve progress" && File.ReadAllBytes(Path.Combine(original, "Game.exe"))[^1] == 0,
            "all paths preserve the player and original distribution");
    }
}
