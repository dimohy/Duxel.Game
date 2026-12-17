using System.Collections.Concurrent;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Client;

internal static partial class Program
{
    private sealed class Notifications : IProgress<ProgressNotificationValue>
    {
        public ConcurrentQueue<ProgressNotificationValue> Entries { get; } = new();
        public void Report(ProgressNotificationValue value) => Entries.Enqueue(value);
    }

    private static async Task ProbeTests(McpClient client, string revision)
    {
        const string project = "Walk", model = "Wayfarer.glb";
        string[] nodes = ["spine", "foot.L"];
        var pose = await Call(client, "film_probe", new { project, revision, model, nodes, count = 17 });
        var values = pose.GetProperty("positions");
        var later = await Call(client, "film_probe", new { project, revision, model, nodes, first = 16 });
        Check(pose.Revision() == revision && values.GetArrayLength() == 17 && values[0][1].GetArrayLength() == 3 &&
            !JsonElement.DeepEquals(values[0], values[16]) && JsonElement.DeepEquals(values[16], later.GetProperty("positions")[0]),
            "Read-only GLB sampling uses both the film clock and the requested node order");
        await Call(client, "film_probe", new { project, revision, model = "../Wayfarer.glb", nodes }, true);
        await Call(client, "film_probe", new { project, revision, model = "film.json", nodes }, true);
        await Call(client, "film_probe", new { project, revision, model, nodes = new[] { "spine", "spine" } }, true);
        await Call(client, "film_probe", new { project, revision, model, nodes = new[] { "Missing" } }, true);
        await Call(client, "film_probe", new { project, revision, model, nodes, count = 241 }, true);
        await Call(client, "film_probe", new { project, revision, model, nodes, first = int.MaxValue }, true);
        await Call(client, "film_probe", new { project, revision, model, nodes, frameRate = 0 }, true);
        await Call(client, "film_probe", new { project, revision, model, nodes, clip = 100 }, true);
        Check((await Call(client, "game_read", new { project })).Revision() == revision,
            "Malformed probe requests never change the project");
    }

    private static async Task FilmTests(McpClient client)
    {
        const string project = "Walk", script = "Film/Scripts/Production.cs", asset = "Film/Assets/film.json";
        var initial = await Call(client, "game_read", new { project, paths = new[] { asset, script } });
        string revision = initial.Revision();
        var api = await Call(client, "game_reference", new { type = "GltfMotion", member = "Skeleton" });
        Check(api.GetProperty("members")[0].GetString()!.Contains("DrawSkeleton") &&
            initial.GetProperty("sources").GetProperty(script).GetString()!.Contains("IFilmScript"),
            "Open a film created without code execution and discover the installed pose API");
        var edits = new[] { new { path = asset, find = "\"camera\": 1", text = "\"camera\": 0, \"showSkeleton\": true" } };
        var notTested = await Call(client, "game_apply", new { project, revision, edits }, true);
        Check(notTested.GetProperty("message").GetString()!.Contains("film_preview"),
            "Game assertions cannot approve a film source change");
        await Call(client, "game_edit", new
        {
            project, revision, edits = new object[] { edits[0], new { path = "Film/Assets/../out.glb", base64 = "AA==" } }
        }, true);
        await Call(client, "game_edit", new
        {
            project, revision, edits = new[] { new { path = "Film/Assets/picture.png", base64 = "!" } }
        }, true);
        await Call(client, "film_blender", new { project, revision, input = "../Walk.blend", destination = "Walk.glb" }, true);
        Check((await Call(client, "game_read", new { project })).Revision() == revision,
            "Invalid film batches and Blender paths leave the project unchanged");
        var preview = await Call(client, "film_preview", new { project, revision, frame = 19 }, image: true);
        var old = revision;
        revision = (await Call(client, "game_edit", new { project, revision, edits })).Revision();
        var stale = await Call(client, "film_preview", new { project, revision = old }, true);
        Check(revision != old && stale.GetProperty("code").GetString() == "revision_conflict",
            "Read and preview the requested revision only");
        var outdatedProbe = await Call(client, "film_probe", new { project, revision = old, model = "Wayfarer.glb", nodes = new[] { "spine" } }, true);
        Check(outdatedProbe.GetProperty("code").GetString() == "revision_conflict", "Never sample an outdated film revision");
        var rear = await Call(client, "film_preview", new { project, revision, frame = 19 }, image: true);
        string? Hash(JsonElement result) => result.GetProperty("result").GetProperty("rgbaSha256").GetString();
        Check(Hash(rear)?.Length == 64 && Hash(preview) != Hash(rear), "Change the camera and inspect the skeleton");
        var broken = await Call(client, "game_edit", new
        {
            project, revision, edits = new[] { new { path = script, find = "surface.Clear(color)", text = "surface.Clear(missing)" } }
        });
        var error = await Call(client, "film_preview", new { project, revision = broken.Revision() }, true);
        Check(error.GetProperty("code").GetString() == "build_failed" &&
            error.GetProperty("diagnostics").EnumerateArray().Any(d =>
                d.GetProperty("file").GetString() == script && d.GetProperty("code").GetString() == "CS0103"),
            "Film compiler errors point to the editable C# source");
        var repair = await Call(client, "game_edit", new
        {
            project, revision = broken.Revision(), edits = new[] { new { path = script,
                text = initial.GetProperty("sources").GetProperty(script).GetString() } }
        });
        Check(repair.Revision() == revision, "Restore the film without changing the game or model");
        await Call(client, "film_preview", new { project, revision, frame = 44 }, true);
        var lantern = await Call(client, "film_create", new { project = "Pass", starter = "lantern" });
        Check(File.Exists(Path.Combine(_workspace, "Pass", "Film", "Assets", "Wayfarer.txt")) &&
            File.Exists(Path.Combine(_workspace, "Pass", "Film", "Assets", "Wayfarer.blend")) &&
            lantern.GetProperty("sources").GetProperty(asset).GetString()!.Contains("Wayfarer.glb"),
            "The packaged lantern includes the rig, model, editable timeline and motion credit");
        await CheckWalkCameras(client, lantern);
        await CancelFilm(client);
        if (!OperatingSystem.IsWindowsVersionAtLeast(6, 2))
        {
            var unsupported = await Call(client, "film_render", new { project, revision }, true);
            Check(unsupported.GetProperty("message").GetString()!.Contains("Media Foundation"), "Explain MP4 host requirements");
            return;
        }

        var progress = new Notifications();
        var range = await Call(client, "film_render", new { project, revision, start = 15, count = 9, poster = 19, frameHashes = true },
            image: true, progress: progress);
        var hashes = File.ReadAllLines(range.GetProperty("frameHashesPath").GetString()!);
        Check(hashes.Length == 9 && hashes[19-15] == Hash(rear) && hashes.Distinct().Count() > 1,
            "Frame hashes use the selected range, cover moving pictures and match direct preview");
        var entries = progress.Entries.ToArray();
        Check(entries.Length >= 2 && entries[0].Progress == 1 && entries[^1].Progress == 9 &&
            entries.All(p => p.Total == 9) && entries.Zip(entries.Skip(1)).All(p => p.First.Progress < p.Second.Progress),
            "Render progress advances in frames and ends when the result is available");
        Check(Hash(range) == Hash(rear) && range.GetProperty("result").GetProperty("audioFrames").GetInt64() == 14400,
            "A range and a preview share the exact pose and use the selected audio duration");
        await Call(client, "film_replace_audio", new { project, revision, runId = range.GetProperty("runId").GetString() }, true);
        var movie = await Call(client, "film_render", new { project, revision, poster = 19 }, image: true);
        Check(!File.Exists(Path.Join(Path.GetDirectoryName(movie.GetProperty("moviePath").GetString()), "frames.sha256")),
            "Per-frame hashing is opt-in");
        var runId = movie.GetProperty("runId").GetString();
        var remix = await Call(client, "film_replace_audio", new { project, revision, runId });
        string source = movie.GetProperty("moviePath").GetString()!;
        string destination = remix.GetProperty("moviePath").GetString()!;
        Check(Hash(movie) == Hash(rear) && File.Exists(source) && File.Exists(destination) && destination != source &&
            remix.GetProperty("result").GetProperty("count").GetInt32() == 44, "Remix a complete render in a new directory");
        // Tamper only with this test's disposable copy.
        File.AppendAllText(destination, "changed");
        var conflict = await Call(client, "film_replace_audio", new
            { project, revision, runId = remix.GetProperty("runId").GetString() }, true);
        Check(conflict.GetProperty("message").GetString()!.Contains("changed after rendering"),
            "Do not remix a changed movie");
    }

    private static async Task CheckWalkCameras(McpClient client, JsonElement lantern)
    {
        const string project = "Pass", path = "Film/Assets/film.json";
        string revision = lantern.Revision();
        async Task<JsonElement> View(int width, int? compare, bool invalid = false)
        {
            var parameters = new { actor = "Wayfarer.glb", walk = 1, wind = 1, lantern = 1, fox = true,
                scarf = "#cc432a", coat = "#16706e", seed = 405, studyAngle = 90, compareAngle = compare, showSkeleton = true };
            var text = JsonSerializer.Serialize(new { width, height = 320, frameRate = 24, frames = 48,
                scenes = new[] { new { name = "Walk", start = 0, end = 48, parameters } } });
            revision = (await Call(client, "game_edit", new { project, revision, edits = new[] { new { path, text } } })).Revision();
            return await Call(client, "film_preview", new { project, revision, frame = 28 }, invalid, image: !invalid);
        }
        var pair = await View(480, 0);
        var repeat = await View(480, 90);
        var result = pair.GetProperty("result");
        Check(result.GetProperty("width").GetInt32() == 480 && result.GetProperty("height").GetInt32() == 320 &&
            result.GetProperty("rgbaSha256").GetString() != repeat.GetProperty("result").GetProperty("rgbaSha256").GetString(),
            "Reframe the second view of a single dressed pose through the installed MCP starter");
        var odd = await View(481, 0, invalid: true);
        Check(odd.GetProperty("message").GetString()!.Contains("compareAngle"),
            "Reject a split camera on an uneven canvas before rendering");
    }

    private static async Task CancelFilm(McpClient client)
    {
        const string project = "CancelShot";
        var fresh = await Call(client, "film_create", new { project, starter = "blank" });
        string output = Path.Combine(_workspace, ".duxel");
        var edited = await Call(client, "game_edit", new
        {
            project, revision = fresh.Revision(), edits = new[] { new { path = "Film/Scripts/Production.cs",
                find = "surface.Clear(color)", text = """{ File.WriteAllText("drawing.flag", "1"); Thread.Sleep(30000); surface.Clear(color); }""" } }
        });
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var running = Call(client, "film_preview", new { project, revision = edited.Revision() }, cancellation: cancel.Token);
        bool Started() => Directory.EnumerateDirectories(output, "film-*").Any(d => File.Exists(Path.Join(d, "drawing.flag")));
        while (!Started() && !running.IsCompleted) await Task.Delay(50, cancel.Token);
        if (running.IsCompleted)
        {
            await running;
            throw new InvalidOperationException("Expected a pending render.");
        }
        cancel.Cancel();
        try { await running; throw new InvalidOperationException("Expected cancellation."); }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (Directory.EnumerateDirectories(output, "film-*").Any()) await Task.Delay(50, limit.Token);
        var reloaded = await Call(client, "game_read", new { project });
        Check(reloaded.Revision() == edited.Revision() &&
            !Directory.EnumerateFileSystemEntries(Path.Join(output, "films", project)).Any(),
            "Cancellation stops the child, discards unfinished output and releases the project");
    }
}
