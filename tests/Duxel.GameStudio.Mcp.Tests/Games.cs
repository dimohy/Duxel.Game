using System.Text.Json;
using ModelContextProtocol.Client;

internal static partial class Program
{
    private static async Task GameTests(McpClient client)
    {
        const string voxel = "Tidekeep";
        var created = await Call(client, "game_create", new { project = voxel, starter = "voxel" });
        var before = await Region(client);
        long initialCount = before.GetProperty("blockCount").GetInt64();
        var change = await Call(client, "game_edit", new
        {
            project = voxel, revision = created.Revision(), blocks = new[]
            {
                new { x = -1, y = 48, z = 0, material = 3, width = 3, height = 2 }
            }
        });
        await InvalidInput(client, "game_edit", new
        {
            project = voxel, revision = change.Revision(), blocks = new[] { new { x = 0, y = 48, z = 0 } }
        });
        await InvalidInput(client, "game_edit", new
        {
            project = voxel, revision = change.Revision(), blocks = new[] { new { x = 0, y = 48, z = 0, material = 0, wtidh = 2 } }
        });
        await InvalidInput(client, "game_test", new
        {
            project = voxel, revision = change.Revision(), steps = new[] { new { tick = 20 } }
        });
        await Call(client, "game_edit", new
        {
            project = voxel, revision = change.Revision(), palette = new[] { new { top = "#GG0000" } }
        }, true);
        var region = await Region(client);
        Check(region.GetProperty("cells").EnumerateArray().All(n => n.GetInt32() == 3) &&
            region.GetProperty("blockCount").GetInt64() == initialCount + 6 && change.Revision() == region.Revision(),
            "Edit and query a voxel box spanning a negative chunk boundary");
        await Call(client, "game_edit", new
        {
            project = voxel, revision = change.Revision(), blocks = new[] { new { x = 0, y = 0, z = 0, material = 254 } }
        }, true);
        var cleared = await Call(client, "game_edit", new
        {
            project = voxel, revision = change.Revision(), blocks = new[]
            {
                new { x = -1, y = 48, z = 0, material = 0, width = 3, height = 2 }
            }
        });
        Check(created.Revision() == cleared.Revision(), "Clearing the box recovers the original world bytes");

        await Exercise(client, voxel, cleared.Revision(), 11, "blocks", initialCount);

        if (_graphics) await CaptureTests(client, voxel, cleared.Revision(), _native);

        await SurvivalTests(client);

        const string puzzle = "SignalGarden";
        var board = await Call(client, "game_create", new { project = puzzle, starter = "relay" });
        await Exercise(client, puzzle, board.Revision(), 11, "won", 1);

        static Task<JsonElement> Region(McpClient client) => Call(client, "game_voxels",
            new { project = voxel, x = -1, y = 48, z = 0, width = 3, height = 2 });
    }

    private static async Task InvalidInput(McpClient client, string name, object args)
    {
        var input = JsonSerializer.Deserialize<Dictionary<string, object?>>(JsonSerializer.Serialize(args, Json))!;
        var reply = await client.CallToolAsync(name, input);
        Check(reply.IsError == true, $"Reject incomplete or misspelled {name} data before execution");
    }

    private static async Task Exercise(McpClient client, string project, string revision, int count, string key, long value)
    {
        var managed = await Call(client, "game_test", new { project, revision, capture = _graphics }, image: _graphics);
        CheckBuildFiles(managed.GetProperty("build"));
        var baseline = managed.GetProperty("report");
        var observations = baseline.GetProperty("result").GetProperty("observations");
        Check(baseline.Revision() == revision && baseline.GetProperty("dynamicCode").GetBoolean() &&
            observations.GetArrayLength() == count && observations[count - 1].GetProperty("state").GetProperty(key).GetInt64() == value,
            $"Run {project} as a managed game and inspect all checkpoints");
        if (_web)
        {
            await InvalidInput(client, "game_publish", new { project, revision, target = "unknown" });
            var web = await Call(client, "game_publish", new { project, revision, target = "web" });
            CheckBuildFiles(web);
            var root = web.GetProperty("directoryPath").GetString()!;
            Check(File.ReadAllText(Path.Join(_workspace, "global.json")).Contains("1.0.100", StringComparison.Ordinal) &&
                !new FileInfo(web.GetProperty("projectFile").GetString()!).Directory!.Parent!
                    .EnumerateDirectories("web-sdk-*").Any(),
                "Resolve the web SDK independently and leave the workspace SDK untouched");
            var index = web.GetProperty("indexHtml").GetString();
            var preview = web.GetProperty("previewHtml").GetString();
            Check(preview == Path.Combine(root, "preview.html") && File.Exists(preview) &&
                web.Revision() == revision && web.GetProperty("rid").GetString() == "browser-wasm" &&
                web.GetProperty("target").GetString() == "web" && index == Path.Combine(root, "index.html") &&
                File.Exists(index) && File.Exists(Path.Combine(root, "duxel", "duxel.js")) &&
                File.Exists(Path.Combine(root, "ThirdParty", "DotNet-NOTICES.txt")) &&
                web.GetProperty("webAot").GetBoolean() && !web.GetProperty("verification").GetBoolean() &&
                !File.ReadAllText(Path.Combine(root, "_framework", "dotnet.js")).Contains("\"Observe\"") &&
                File.Exists(Path.Combine(root, "_framework", "duxel.assets")) &&
                Directory.EnumerateFiles(Path.Combine(root, "_framework"), "*.wasm").Select(Path.GetFileName)
                    .SequenceEqual(["dotnet.native.wasm"]) &&
                !Directory.EnumerateFiles(root, "*.dll", SearchOption.AllDirectories).Any(),
                $"Publish {project} with the WebAssembly runtime, HTML, modules and notices");
            var again = await Call(client, "game_publish", new { project, revision, target = "web" });
            Check(again.GetProperty("cached").GetBoolean() && again.GetProperty("indexHtml").GetString() == index,
                $"Reuse only {project}'s matching web output");
        }
        if (!_native) return;
        var publish = await Call(client, "game_publish", new { project, revision });
        CheckBuildFiles(publish);
        string folder = publish.GetProperty("directoryPath").GetString()!;
        string exe = publish.GetProperty("executable").GetString()!;
        Check(File.Exists(exe) && !File.Exists(Path.Combine(folder, project + ".dll")) &&
            !File.Exists(Path.Combine(folder, "Duxel.Game.dll")) && File.Exists(Path.Combine(folder, "Duxel.Game.NOTICE.txt")),
            $"Publish {project} without managed game assemblies");
        if (OperatingSystem.IsWindows())
            Check(File.Exists(Path.Combine(folder, "msquic.dll")) &&
                File.Exists(Path.Combine(folder, "ThirdParty", "DotNet-LICENSE.txt")) &&
                File.Exists(Path.Combine(folder, "ThirdParty", "DotNet-NOTICES.txt")),
                $"Include the Windows QUIC transport and runtime notices in {project}");
        var test = await Call(client, "game_test", new { project, revision, capture = _graphics, native = true }, image: _graphics);
        var native = test.GetProperty("report");
        Check(native.Revision() == revision && !native.GetProperty("dynamicCode").GetBoolean() &&
            !publish.GetProperty("verification").GetBoolean() && test.GetProperty("build").GetProperty("verification").GetBoolean() &&
            publish.GetProperty("directoryPath").GetString() != test.GetProperty("build").GetProperty("directoryPath").GetString() &&
            publish.GetProperty("sha256").GetString() != test.GetProperty("build").GetProperty("sha256").GetString() &&
            JsonElement.DeepEquals(baseline.GetProperty("result"), native.GetProperty("result")),
            $"{project} NativeAOT matches every managed checkpoint in a separate verification player");
        var cached = await Call(client, "game_publish", new { project, revision });
        Check(cached.GetProperty("cached").GetBoolean() &&
            cached.GetProperty("sha256").GetString() == publish.GetProperty("sha256").GetString() &&
            cached.GetProperty("directoryPath").GetString() == folder,
            $"{project} publishing after a test still returns the production player");
    }
}
