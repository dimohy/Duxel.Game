using System.Diagnostics;
using System.Text.Json;

namespace Duxel.GameStudio.Projects;

internal static class ProjectCommand
{
    public const string Help = """
        Duxel Studio
          duxel-studio                                 Open the editor (Ctrl+N to create, Ctrl+O to open)
          duxel-studio --new <folder> [--starter blank|relay|voxel|survival]
          duxel-studio --project <folder> [--play|--build|--publish]
          duxel-studio --project <folder> --test [--native] [--capture]
          duxel-studio --mcp-config --workspace <parent-folder> [--allow-code]
          duxel-studio --mcp --workspace <parent-folder> [--allow-code]
          duxel-studio --scene <template-or-yaml> [--play]
          duxel-studio --verify <output-folder>
        --publish builds a NativeAOT desktop player. Keep the entire output folder.
        Only run projects or enable --allow-code in a trusted workspace. Scripts run as your user.
        """;

    public static string McpConfig(string folder, bool allowCode)
    {
        // Some stdio clients on Windows split the command at the first space. Keep paths in argv,
        // including the actual installed tool assembly and workspaces with localized names.
        const string command = "dotnet";
        var args = new List<string> { typeof(ProjectCommand).Assembly.Location, "--mcp", "--workspace", Path.GetFullPath(folder) };
        if (allowCode) args.Add("--allow-code");
        return JsonSerializer.Serialize(new { mcpServers = new { duxel = new { command, args } } },
            new JsonSerializerOptions { WriteIndented = true });
    }

    public static async Task<int> RunAsync(string[] args)
    {
        using var stop = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
        if (args is ["--mcp-config", "--workspace", _] or ["--mcp-config", "--workspace", _, "--allow-code"])
        {
            Console.WriteLine(McpConfig(args[2], args.Length == 4));
            return 0;
        }
        if (args is ["--mcp", "--workspace", _] or ["--mcp", "--workspace", _, "--allow-code"])
        {
            var server = new Mcp.StudioMcp(new StudioWorkspace(args[2], args.Length == 4));
            await server.RunAsync(stop.Token);
            return 0;
        }
        if (args is ["--new", _, ..] or ["--project", _, ..])
        {
            string folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(args[1]));
            string project = ProjectPath.Project(Path.GetFileName(folder));
            var workspace = new StudioWorkspace(Path.GetDirectoryName(folder)!, true);
            using var lease = workspace.Lock(project);
            if (args is ["--new", _] or ["--new", _, "--starter", _])
            {
                var created = workspace.Create(project, args.Length == 4 ? args[3] : "blank");
                Console.WriteLine($"Created {folder} ({created.Revision}).");
                return 0;
            }
            if (args is ["--project", _, "--test", ..] && args[3..].All(s => s is "--native" or "--capture") &&
                args[3..].Distinct().Count() == args.Length - 3)
            {
                var files = workspace.Read(project);
                var run = await PlayerCompiler.TestAsync(workspace, files, args.Contains("--native"), files.PlayTest(),
                    args.Contains("--capture"), stop.Token);
                Console.WriteLine(JsonSerializer.Serialize(run, JsonSerializerOptions.Web));
                return run.Report.Result.Passed ? 0 : 2;
            }
            if (args is ["--project", _, "--play" or "--build" or "--publish"])
            {
                var files = workspace.Read(project);
                var build = await PlayerCompiler.BuildAsync(workspace, files, args[2] == "--publish", stop.Token);
                Console.WriteLine(JsonSerializer.Serialize(build, JsonSerializerOptions.Web));
                if (args[2] != "--play") return 0;
                lease.Dispose();
                using var game = Process.Start(new ProcessStartInfo(build.Executable)
                    { WorkingDirectory = build.DirectoryPath, UseShellExecute = false })
                    ?? throw new InvalidOperationException("Unable to start game.");
                await game.WaitForExitAsync();
                return game.ExitCode;
            }
        }
        throw new ArgumentException(Help);
    }
}
