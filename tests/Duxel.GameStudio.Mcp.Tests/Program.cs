using System.Diagnostics;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

internal static partial class Program
{
    private static readonly List<string> Checks = [];
    private static string _studio = null!, _workspace = null!;
    private static bool _native, _graphics, _web;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private static async Task Main(string[] args)
    {
        _studio = Path.GetFullPath(args[0]);
        string output = Directory.CreateDirectory(args[1]).FullName;
        _workspace = Path.Combine(output, "Studio workspace");
        if (Directory.Exists(_workspace)) throw new IOException("Use a new output directory.");
        _native = args.Contains("--native");
        _graphics = args.Contains("--graphics");
        _web = args.Contains("--web");
        await using (var author = await Connect(false))
        {
            var editing = await author.ListToolsAsync();
            Check(author.ServerInfo?.Name == "duxel-studio" && editing.Count == 6 &&
                editing.All(t => t.Name is not ("game_apply" or "game_build" or "game_publish" or "game_test" or "game_play" or "game_replay")),
                "Studio handshake and edit-only tool discovery");
            await Call(author, "game_create", new { project = "Drift" });
        }
        await using var client = await Connect(true);
        var tools = await client.ListToolsAsync();
        File.WriteAllText(Path.Combine(output, "tools.json"), JsonSerializer.Serialize(tools.Select(t => t.ProtocolTool), Json));
        Check(tools.Count == 12 && tools.All(t => !string.IsNullOrWhiteSpace(t.Description)), "Trusted MCP tool contracts");
        var info = await Call(client, "game_workspace", new { });
        Check(info.GetProperty("projects")[0].GetString() == "Drift" && info.GetProperty("allowCode").GetBoolean(),
            "Reopen a project after restarting Studio");
        var api = await Call(client, "game_reference", new { type = "GameScript", member = "Observe" });
        Check(api.GetProperty("count").GetInt32() == 1, "Read installed script method signatures");
        var ray = await Call(client, "game_reference", new { type = "VoxelWorld", member = "Raycast" });
        Check(ray.GetProperty("members").GetRawText().Contains("out VoxelHit"), "Use exact C# output modifiers in API hints");
        await ControlTests(client);
        await ProjectTests(client);
        await RecoveryTests(client);
        await CandidateTests(client);
        await GameTests(client);
        File.WriteAllText(Path.Combine(output, "results.json"), JsonSerializer.Serialize(new
            { checks = Checks, native = _native, graphics = _graphics, web = _web, version = client.ServerInfo?.Version ?? throw new InvalidDataException("Server version missing") }, Json));
        Console.WriteLine($"PASS {Checks.Count} Studio MCP checks.");
    }

    private static async Task<McpClient> Connect(bool trusted)
    {
        // Launch the exact server configuration the Studio toolbar copies for the user.
        bool dll = _studio.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
        var start = new ProcessStartInfo(dll ? "dotnet" : _studio)
        {
            RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true
        };
        if (dll) start.ArgumentList.Add(_studio);
        start.ArgumentList.Add("--mcp-config");
        start.ArgumentList.Add("--workspace");
        start.ArgumentList.Add(_workspace);
        if (trusted) start.ArgumentList.Add("--allow-code");
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Unable to export the configuration.");
        var settings = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        if (process.ExitCode != 0) throw new InvalidOperationException("MCP configuration failed.");
        using var config = JsonDocument.Parse(settings);
        var server = config.RootElement.GetProperty("mcpServers").GetProperty("duxel");
        var args = server.GetProperty("args").Deserialize<string[]>()!;
        string command = server.GetProperty("command").GetString()!;
        Check(command == "dotnet" && File.Exists(args[0]) && args.Contains(_workspace) && args.Contains("--allow-code") == trusted,
            trusted ? "Export trusted workspace settings" : "Export edit-only settings");
        var transport = new StdioClientTransport(new()
        {
            Command = command, Arguments = args, StandardErrorLines = Console.Error.WriteLine
        });
        return await McpClient.CreateAsync(transport);
    }

    private static async Task<JsonElement> Call(McpClient client, string name, object args, bool error = false, bool image = false)
    {
        var input = JsonSerializer.Deserialize<Dictionary<string, object?>>(JsonSerializer.Serialize(args, Json))!;
        var reply = await client.CallToolAsync(name, input);
        var text = reply.Content.OfType<TextContentBlock>().Single().Text!;
        if ((reply.IsError == true) != error || reply.StructuredContent == null)
            throw new InvalidOperationException($"Unexpected {name} response: {text}");
        var result = JsonDocument.Parse(text).RootElement.Clone();
        if (!JsonElement.DeepEquals(result, reply.StructuredContent.Value)) throw new InvalidDataException("Structured and text results differ.");
        if (image)
        {
            var png = reply.Content.OfType<ImageContentBlock>().Single();
            var data = File.ReadAllBytes(result.GetProperty("imagePath").GetString()!);
            Check(png.MimeType == "image/png" && data.Length > 4096 && data.AsSpan().SequenceEqual(png.DecodedData.Span),
                "MCP returns the exact rendered PNG");
        }
        return result;
    }

    private static void Check(bool passed, string label)
    {
        if (!passed) throw new InvalidOperationException(label);
        Checks.Add(label);
        Console.WriteLine("PASS " + label);
    }

    private static string Revision(this JsonElement result) => result.GetProperty("revision").GetString()!;

    private static async Task ProjectTests(McpClient client)
    {
        const string project = "Drift";
        var initial = await Call(client, "game_read", new { project, paths = new[] { "Scripts/Game.cs", "scene.yaml" } });
        string revision = initial.Revision();
        var edited = await Call(client, "game_edit", new
        {
            project, revision, edits = new[]
            {
                new { path = "Scripts/Game.cs", find = "_ticks++;", text = "_ticks += input.IsDown(GameButtons.Right) ? 3 : 1;" },
                new { path = "scene.yaml", find = "Drift", text = "Daybreak" }
            }
        });
        Check(edited.Revision() != revision && edited.GetProperty("scene").GetProperty("name").GetString() == "Daybreak",
            "Apply script and YAML edits together");
        var conflict = await Call(client, "game_edit", new
            { project, revision, edits = new[] { new { path = "Scripts/Game.cs", text = "stale" } } }, true);
        Check(conflict.GetProperty("code").GetString() == "revision_conflict", "Refuse a stale revision");
        revision = edited.Revision();
        var run = await Call(client, "game_test", new
        {
            project, revision, steps = new[] { new { ticks = 5, buttons = "Right", expect = new { ticks = 15 } } }
        });
        Check(run.GetProperty("report").GetProperty("result").GetProperty("passed").GetBoolean(), "Execute edited C# from MCP");
    }
}
