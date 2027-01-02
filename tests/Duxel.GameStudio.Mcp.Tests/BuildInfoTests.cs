using System.Security.Cryptography;
using System.Text.Json;
using ModelContextProtocol.Client;

internal static partial class Program
{
    private static string FileDigest(string file)
    {
        using var stream = File.OpenRead(file);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    private static void CheckBuildFiles(JsonElement build)
    {
        string folder = build.GetProperty("directoryPath").GetString()!;
        string source = Path.GetDirectoryName(build.GetProperty("projectFile").GetString()!)!;
        string target = build.GetProperty("target").GetString()!;
        var info = build.GetProperty("buildInfo");
        var host = info.GetProperty("host");
        var player = info.GetProperty("player");
        var manifest = Path.Join(source, "build-info.json");
        using var document = JsonDocument.Parse(File.ReadAllBytes(manifest));
        Check(JsonElement.DeepEquals(info, document.RootElement) &&
            File.ReadAllText(Path.Join(source, ".built")) == FileDigest(manifest) &&
            build.GetProperty("sha256").GetString() == FileDigest(build.GetProperty("executable").GetString()!) &&
            info.GetProperty("outputSha256").GetString()?.Length == 64, $"{target} output and build record are linked");
        Check(JsonElement.DeepEquals(host.GetProperty("game"), player.GetProperty("game")) &&
            player.GetProperty("game").GetProperty("sha256").GetString() == FileDigest(Path.Join(source, "lib", "Duxel.Game.dll")),
            $"{target} identifies the exact game DLL");
        foreach (var part in new[] { "game", "duxel" })
        {
            var a = player.GetProperty(part);
            var name = part == "game" ? "Duxel.Game" : "Duxel.Core";
            var sha = a.GetProperty("sha256").GetString();
            Check(a.GetProperty("name").GetString() == name && a.GetProperty("version").GetString()?.Length > 0 &&
                a.GetProperty("modified").ValueKind is JsonValueKind.True or JsonValueKind.False or JsonValueKind.Null &&
                a.GetProperty("commit").GetString()?.Length is null or 40 or 64 && sha?.Length == 64 &&
                (target != "managed" || sha == FileDigest(Path.Join(folder, name + ".dll"))),
                $"{target} reports the {name} compiler input");
        }
    }

    private static async Task CheckCache(McpClient client, string project, string revision, JsonElement first, JsonElement repeat)
    {
        CheckBuildFiles(first);
        Check(JsonElement.DeepEquals(first.GetProperty("buildInfo"), repeat.GetProperty("buildInfo")) &&
            first.GetProperty("sha256").GetString() == repeat.GetProperty("sha256").GetString() &&
            !first.GetProperty("cached").GetBoolean() && repeat.GetProperty("cached").GetBoolean(),
            "The cached executable retains its original build information");
        var source = Path.GetDirectoryName(first.GetProperty("projectFile").GetString()!)!;
        var folder = first.GetProperty("directoryPath").GetString()!;
        foreach (var path in new[] { Path.Join(source, "build-info.json"), Path.Join(folder, "Duxel.Game.dll") })
        {
            byte[] original = File.ReadAllBytes(path);
            try
            {
                File.WriteAllBytes(path, [.. original, 32]);
                var rejected = await Call(client, "game_build", new { project, revision }, true);
                Check(rejected.GetProperty("code").GetString() == "InvalidDataException", $"Reject a changed {Path.GetFileName(path)}");
            }
            finally { File.WriteAllBytes(path, original); }
        }
        var restored = await Call(client, "game_build", new { project, revision });
        Check(restored.GetProperty("cached").GetBoolean(), "Unchanged cache entries remain usable");
    }

    private static async Task BuildInfoTests(string output)
    {
        const string project = "BuildProbe";
        JsonElement host;
        await using (var editing = await Connect(false))
        {
            host = (await Call(editing, "game_workspace", new { })).GetProperty("host");
            Check(host.GetProperty("studio").GetProperty("version").GetString()!.StartsWith(editing.ServerInfo!.Version, StringComparison.Ordinal),
                "The MCP handshake matches the installed Studio");
        }

        await using var client = await Connect(true);
        string revision = (await Call(client, "game_create", new { project })).Revision();
        var build = await Call(client, "game_build", new { project, revision });
        await CheckCache(client, project, revision, build, await Call(client, "game_build", new { project, revision }));
        Check(JsonElement.DeepEquals(host, build.GetProperty("buildInfo").GetProperty("host")), "Edit-only and trusted hosts agree");
        var test = (await Call(client, "game_test", new { project, revision })).GetProperty("build");
        CheckBuildFiles(test);
        var start = await Call(client, "game_play", new { project, revision, action = "start" });
        var session = start.GetProperty("session").GetString();
        var inspect = await Call(client, "game_play", new { project, revision, session, action = "inspect" });
        await Call(client, "game_play", new { project, revision, session, action = "stop" });
        var replay = await Call(client, "game_replay", new { project, revision });
        foreach (var reply in new[] { start, inspect, replay })
            Check(JsonElement.DeepEquals(test.GetProperty("buildInfo"), reply.GetProperty("buildInfo")) &&
                test.GetProperty("sha256").GetString() == reply.GetProperty("sha256").GetString(),
                "Play and replay identify the test player they ran");
        var builds = new List<JsonElement> { build, test };
        foreach (var target in new[] { "native", "web" })
        {
            if (target == "native" ? !_native : !_web) continue;
            var published = await Call(client, "game_publish", new { project, revision, target });
            CheckBuildFiles(published);
            builds.Add(published);
        }
        File.WriteAllText(Path.Join(output, "builds.json"), JsonSerializer.Serialize(builds, Json));
        Console.WriteLine($"PASS {Checks.Count} Studio build checks.");
    }
}
