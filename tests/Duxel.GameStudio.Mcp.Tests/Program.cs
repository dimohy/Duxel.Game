using System.Diagnostics;
using System.Text.Json;
using ModelContextProtocol;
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
        if (args is ["--operation", var operation, "--source", var input, "--output", var outputDir])
        {
            SoundFixture(operation, input, outputDir);
            return;
        }
        _studio = Path.GetFullPath(args[0]);
        string output = Directory.CreateDirectory(args[1]).FullName;
        _workspace = Path.Combine(output, "Studio workspace");
        if (Directory.Exists(_workspace)) throw new IOException("Use a new output directory.");
        // Generated game and film projects must not inherit an incompatible SDK from a containing repository.
        Directory.CreateDirectory(_workspace);
        File.WriteAllText(Path.Combine(_workspace, "global.json"),
            """{"sdk":{"version":"1.0.100","rollForward":"disable"}}""");
        _native = args.Contains("--native");
        _graphics = args.Contains("--graphics");
        _web = args.Contains("--web");
        if (args.Contains("--build-info"))
        {
            await BuildInfoTests(output);
            return;
        }
        if (args.Contains("--minimize"))
        {
            await MinimizedPlayerTests(output);
            return;
        }
        PublicationTests(output);
        await using (var author = await Connect(false))
        {
            var editing = await author.ListToolsAsync();
            Check(author.ServerInfo?.Name == "duxel-studio" && editing.Count == 9 && editing.Any(t => t.Name == "film_probe_plate") &&
                editing.Any(t => t.Name == "film_create") && editing.Any(t => t.Name == "film_probe") &&
                editing.All(t => t.Name is not ("game_apply" or "game_build" or "game_publish" or "game_test" or "game_play" or "game_replay"
                    or "film_prepare" or "film_preview" or "film_render" or "film_replace_audio" or "film_blender")),
                "Studio handshake and edit-only tool discovery");
            await Call(author, "game_create", new { project = "Drift" });
            var initial = await Call(author, "film_create", new { project = "Walk", starter = "model" });
            await ProbeTests(author, initial.Revision());
        }
        await using var client = await Connect(true);
        var tools = await client.ListToolsAsync();
        File.WriteAllText(Path.Combine(output, "tools.json"), JsonSerializer.Serialize(tools.Select(t => t.ProtocolTool), Json));
        Check(tools.Count == 20 && tools.All(t => !string.IsNullOrWhiteSpace(t.Description)) &&
            tools.Select(t => t.Name).Where(n => n.StartsWith("film_", StringComparison.Ordinal)).Order(StringComparer.Ordinal)
                .SequenceEqual(["film_blender", "film_create", "film_prepare", "film_preview", "film_probe", "film_probe_plate", "film_render", "film_replace_audio"]),
            "Trusted MCP tool contracts");
        var info = await Call(client, "game_workspace", new { });
        Check(info.GetProperty("projects")[0].GetString() == "Drift" && info.GetProperty("allowCode").GetBoolean(),
            "Reopen a project after restarting Studio");
        var api = await Call(client, "game_reference", new { type = "GameScript", member = "Observe" });
        Check(api.GetProperty("count").GetInt32() == 1, "Read installed script method signatures");
        var ray = await Call(client, "game_reference", new { type = "VoxelWorld", member = "Raycast" });
        Check(ray.GetProperty("members").GetRawText().Contains("out VoxelHit"), "Use exact C# output modifiers in API hints");
        await FilmTests(client);
        await SoundTests(client);
        if (_graphics) await FilmEditorTests(client, output);
        if (!args.Contains("--film-only"))
        {
            await ControlTests(client);
            await ProjectTests(client);
            await RecoveryTests(client);
            await CandidateTests(client);
            await GameTests(client);
        }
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
            Command = command, Arguments = args, StandardErrorLines = Console.Error.WriteLine,
            EnvironmentVariables = new Dictionary<string, string?>
            {
                ["DUXEL_FILM_PROVIDER"] = Path.Combine(AppContext.BaseDirectory,
                    "Duxel.GameStudio.Mcp.Tests" + (OperatingSystem.IsWindows() ? ".exe" : ""))
            }
        });
        return await McpClient.CreateAsync(transport);
    }

    private static async Task<JsonElement> Call(McpClient client, string name, object args, bool error = false, bool image = false,
        IProgress<ProgressNotificationValue>? progress = null, CancellationToken cancellation = default)
    {
        var input = JsonSerializer.Deserialize<Dictionary<string, object?>>(JsonSerializer.Serialize(args, Json))!;
        var reply = await client.CallToolAsync(name, input, progress, cancellationToken: cancellation);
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
        var musicApi = await Call(client, "game_reference", new { type = "GameEffects", member = "RegisterMusicAsync" });
        Check(musicApi.GetProperty("count").GetInt32() == 1, "Discover optional music without opening an audio device");
        const string config = "Assets/music.json";
        foreach (var bad in new[] { "{", "{}", """{"opus":false}""", """{"opus":true,"opus":true}""" })
            await Call(client, "game_edit", new { project, revision, edits = new[] { new { path = config, text = bad } } }, true);
        Check((await Call(client, "game_read", new { project })).Revision() == revision,
            "Reject malformed or ambiguous music settings without changing the project revision");
        var music = await Call(client, "game_edit", new
            { project, revision, edits = new[] { new { path = config, text = """{"opus":true}""" } } });
        revision = music.Revision();
        Check((await Call(client, "game_read", new { project })).GetProperty("music").GetProperty("opus").GetBoolean(),
            "Read back music enabled without voice");
        var edited = await Call(client, "game_edit", new
        {
            project, revision, edits = new[]
            {
                // In a silent player, two one-frame sounds must fit on successive
                // ticks, but the same channel is still occupied within a tick.
                new { path = "Scripts/Game.cs", find = "private long _ticks;", text = """
                    private long _ticks;
                    private readonly GameEffects _audio = new(1);
                    public override void Stop() => _audio.Dispose();
                    """ },
                new { path = "Scripts/Game.cs", find = "_ticks++;", text = """
                    if (_ticks == 0) _audio.Register(1, new SoundClip(48000, 1, [0.25f]));
                    if (_audio.SupportsMusic && !SupportsVoice && _audio.Play(1) != default && _audio.Play(1) == default)
                        _ticks += input.IsDown(GameButtons.Right) ? 3 : 1;
                    """ },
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
        Check(run.GetProperty("report").GetProperty("result").GetProperty("passed").GetBoolean(), "Execute edited C# from MCP and release one-shot audio channels on the simulation clock");
    }
}
