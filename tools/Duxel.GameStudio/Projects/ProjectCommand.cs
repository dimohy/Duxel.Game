using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Duxel.Game;

namespace Duxel.GameStudio.Projects;

internal static class ProjectCommand
{
    public const string Help = """
        Duxel Studio
          duxel-studio                                 Open the editor (Ctrl+N to create, Ctrl+O to open)
          duxel-studio --new <folder> [--starter blank|relay|voxel|survival]
          duxel-studio --project <folder> [--play|--build|--publish|--publish-web|--play-web]
          duxel-studio --project <folder> --build-test [--native|--web]
          duxel-studio --project <folder> --play-web --verify
          duxel-studio --project <folder> --test [--native] [--capture]
          duxel-studio --build-info                  Show the installed Studio and engine versions, commits and hashes
          duxel-studio --mcp-config --workspace <parent-folder> [--allow-code]
          duxel-studio --mcp --workspace <parent-folder> [--allow-code]
          duxel-studio --scene <template-or-yaml> [--play]
          duxel-studio --verify <output-folder>
          duxel-studio --project <folder> --verify <output-folder> [--film-check <plan.json> --allow-code]
        --film-check runs trusted editor actions and saves any requested source edits in the project.
          duxel-studio --init-update-key <game>         Show or create the Windows signing key's public part
          duxel-studio --update-feed <game> <game.zip> <output-folder>
        --build-test includes test controls in an isolated build. Do not distribute this output.
        --publish builds a NativeAOT desktop player. Keep the entire output folder.
        --publish-web creates a WebAssembly player. Open previewHtml directly or serve directoryPath over HTTP.
        --play-web also serves the web player on loopback until you press Enter or Ctrl+C.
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
        if (args is ["--init-update-key", _] or ["--update-feed", _, _, _])
        {
            if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Use the Windows key store.");
            string app = ProjectPath.Project(args[1]);
            string name = "Duxel.Game.Update." + app;
            var provider = CngProvider.MicrosoftSoftwareKeyStorageProvider;
            bool create = args[0] == "--init-update-key";
            using var handle = create && !CngKey.Exists(name, provider)
                ? CngKey.Create(CngAlgorithm.ECDsaP256, name, new CngKeyCreationParameters
                {
                    Provider = provider, KeyUsage = CngKeyUsages.Signing, ExportPolicy = CngExportPolicies.None
                })
                : CngKey.Open(name, provider);
            using var signer = new ECDsaCng(handle);
            if (create)
            {
                Console.WriteLine(Convert.ToBase64String(signer.ExportSubjectPublicKeyInfo()));
                return 0;
            }
            var channel = GameUpdateBundle.Publish(app, args[2], args[3], signer);
            Console.WriteLine($"Published {app} v{channel.Version} to {args[3]}");
            return 0;
        }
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
            bool verification = args is ["--project", _, "--build-test"] or
                ["--project", _, "--build-test", "--native" or "--web"] or ["--project", _, "--play-web", "--verify"];
            if (verification || args is ["--project", _, "--play" or "--build" or "--publish" or "--publish-web" or "--play-web"])
            {
                var files = workspace.Read(project);
                var target = args[^1] switch
                {
                    "--publish" or "--native" => PlayerTarget.Native,
                    "--publish-web" or "--play-web" or "--web" or "--verify" => PlayerTarget.Web,
                    _ => PlayerTarget.Managed
                };
                var build = await PlayerCompiler.BuildAsync(workspace, files, target, stop.Token, verification: verification);
                if (args[2] == "--play-web")
                {
                    lease.Dispose();
                    using var preview = new WebPreview(build, folder);
                    Console.WriteLine(JsonSerializer.Serialize(new { build, preview.Url }, JsonSerializerOptions.Web));
                    try
                    {
                        if (Console.IsInputRedirected)
                            await Console.In.ReadLineAsync(stop.Token);
                        else
                            await Task.Run(Console.ReadLine).WaitAsync(stop.Token);
                    }
                    catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
                    return 0;
                }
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
