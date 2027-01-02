using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Duxel.Game;
using Duxel.Game.Content;

namespace Duxel.GameStudio.Projects;

internal sealed record BuildDiagnostic(string File, int Line, int Column, string Code, string Message);
internal sealed class BuildFailure(BuildDiagnostic[] diagnostics, string message) : Exception(message)
{
    public BuildDiagnostic[] Diagnostics { get; } = diagnostics;
}

internal enum PlayerTarget { Managed, Native, Web }
internal sealed record PlayerBuild(string Revision, string Target, string Rid, string ProjectFile, string Executable,
    string Sha256, bool Cached, long ElapsedMs, BuildInfo BuildInfo)
{
    public string DirectoryPath => Path.GetDirectoryName(Executable)!;
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public bool? WebAot { get; init; }
    public bool Verification { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? IndexHtml => Target == "web" ? Executable : null;
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? PreviewHtml => Target == "web" ? Path.Combine(DirectoryPath, "preview.html") : null;
}

internal sealed record PlayReport(string Revision, bool DynamicCode, GamePlayResult Result);
internal sealed record PlayRun(PlayerBuild Build, PlayReport Report, string? ImagePath, long ElapsedMs);

internal static partial class PlayerCompiler
{
    private static readonly Assembly Tool = typeof(PlayerCompiler).Assembly;
    private static readonly string RuntimeVersion = Tool.GetCustomAttributes<AssemblyMetadataAttribute>()
        .Single(a => a.Key == "DuxelRuntime").Value!;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    // Use the tool and engine files as build inputs. A tool update or source change
    // gets a fresh staging directory, so an old executable cannot satisfy a new request.
    private static string BuildKey(ProjectFiles files, PlayerTarget target, WebToolchain? toolchain, bool verification)
    {
        var host = HostBuild;
        string seed = $"{files.Name}:{files.Revision}:{host.Studio.Sha256}:" +
            $"{host.Content.Sha256}:{host.Game.Sha256}:{host.Duxel.Sha256}:" +
            $"{RuntimeInformation.RuntimeIdentifier}:{RuntimeVersion}:{target}:{verification}";
        if (toolchain != null) seed += $":{toolchain.Sdk}:nativeaot-wasm";
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(seed)))[..24];
    }

    public static Task<PlayerBuild> BuildTestAsync(StudioWorkspace workspace, ProjectFiles files, bool native,
        CancellationToken token, string? baseRevision = null) =>
        BuildAsync(workspace, files, native ? PlayerTarget.Native : PlayerTarget.Managed, token, baseRevision, verification: true);

    public static async Task<PlayerBuild> BuildAsync(StudioWorkspace workspace, ProjectFiles files, PlayerTarget platform,
        CancellationToken token, string? baseRevision = null, bool verification = false)
    {
        if (!workspace.AllowCode) throw new InvalidOperationException("Start a trusted workspace with --allow-code.");
        var watch = Stopwatch.StartNew();
        var scene = files.Validate();
        string target = platform.ToString().ToLowerInvariant();
        bool web = platform == PlayerTarget.Web, native = platform == PlayerTarget.Native;
        string parent = StudioWorkspace.Child(workspace.Output, files.Name);
        Directory.CreateDirectory(parent);
        var toolchain = web ? await WebToolchain.ResolveAsync(parent, token) : null;
        string key = BuildKey(files, platform, toolchain, verification);
        string destination = StudioWorkspace.Child(parent, target + (verification ? "-test-" : "-") + key);
        string exe = web ? "index.html" : files.Name + (OperatingSystem.IsWindows() ? ".exe" : "");
        string rid = web ? "browser-wasm" : RuntimeInformation.RuntimeIdentifier;
        string Output(string root) => web ? StudioWorkspace.Child(StudioWorkspace.Child(root, "out"), "wwwroot")
            : StudioWorkspace.Child(root, "out");
        const string manifest = "build-info.json";
        PlayerBuild Result(bool cached, BuildInfo info)
        {
            var path = StudioWorkspace.Child(Output(destination), exe);
            return new(files.Revision, target, rid, Path.Combine(destination, "Game.csproj"),
                path, Hash(path), cached, watch.ElapsedMilliseconds, info) { WebAot = web ? true : null, Verification = verification };
        }

        if (Directory.Exists(destination))
        {
            string done = StudioWorkspace.Child(destination, ".built");
            string output = Output(destination);
            string report = StudioWorkspace.Child(destination, manifest);
            if (!File.Exists(done) || !File.Exists(report) || !Directory.Exists(output) ||
                File.ReadAllText(done) != Hash(report) || JsonSerializer.Deserialize<BuildInfo>(File.ReadAllBytes(report), Json) is not { } info ||
                info.Host != HostBuild || info.Player?.Game != HostBuild.Game || info.Player.Duxel == null || info.OutputSha256 != OutputHash(output))
                throw new InvalidDataException($"Build output changed. Move '{destination}' aside, then build again.");
            if (web) WebPreview.Validate(output);
            return Result(true, info);
        }

        var temp = ProjectIO.CreateTempSubdirectoryIn(parent, "build-");
        try
        {
            string dir = temp.FullName;
            Prepare(dir, files, scene, web, verification);
            var args = new List<string> { native || web ? "publish" : "build", "Game.csproj", "-c", "Release", "-o", "out",
                "--nologo", "-v:q", "-m:4", "-warnaserror", "-p:Utf8Output=true", "-clp:NoSummary;ForceNoAlign" };
            if (native) args.AddRange(["-r", rid, "--self-contained", "true", "-p:PublishAot=true"]);
            var result = await ChildProcess.RunAsync("dotnet", args, dir, native || web ? 900 : 180, token);
            CheckBuild(dir, result);
            string output = Output(dir);
            if (web) WebPreview.Validate(output);
            foreach (var file in new[] { exe, "Duxel.Game.NOTICE.txt", "Duxel.Game.LICENSE.txt" })
                if (!File.Exists(Path.Combine(output, file))) throw new IOException($"Missing build output: {file}.");
            if (native && OperatingSystem.IsWindows() && !File.Exists(Path.Combine(output, "msquic.dll")))
                throw new IOException("Missing Windows NativeAOT transport: msquic.dll.");
            var info = new BuildInfo(HostBuild, ReadPlayerInputs(dir, output, platform == PlayerTarget.Managed), OutputHash(output));
            string report = Path.Combine(dir, manifest);
            File.WriteAllBytes(report, JsonSerializer.SerializeToUtf8Bytes(info, Json));
            File.WriteAllText(Path.Combine(dir, ".built"), Hash(report));
            // Recheck after compilation: the editor or a human may have saved outside this process.
            workspace.Read(files.Name, baseRevision ?? files.Revision);
            // Publish the source snapshot and player as one directory. Keep intermediate compiler data out.
            foreach (string folder in new[] { "obj", "bin" })
            {
                string path = Path.Combine(dir, folder);
                if (Directory.Exists(path)) Directory.Delete(path, true);
            }
            ProjectIO.PublishDirectory(dir, destination, token, () => workspace.Read(files.Name, baseRevision ?? files.Revision));
            return Result(false, info);
        }
        finally { if (Directory.Exists(temp.FullName)) await temp.DeleteWhenReleasedAsync(); }
    }

    private static void CheckBuild(string dir, (int Code, string Output) result)
    {
        if (result.Code == 0) return;
        string log = result.Output.Replace(dir + Path.DirectorySeparatorChar, "", StringComparison.OrdinalIgnoreCase);
        var diagnostics = Diagnostics(log);
        throw new BuildFailure(diagnostics, diagnostics.Length == 0 ? log.Trim() :
            string.Join("\n", diagnostics.Select(d => $"{d.File}({d.Line},{d.Column}): {d.Code} {d.Message}")));
    }

    private static void WriteBuildDefaults(string dir)
    {
        // The SDK resolver runs before MSBuild. A parent repository may pin a different major SDK.
        File.WriteAllText(Path.Combine(dir, "global.json"), Starters.Resource("build/global.json"));
        foreach (string name in new[] { "Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props" })
            File.WriteAllText(Path.Combine(dir, name), "<Project />");
    }

    private static void Prepare(string dir, ProjectFiles files, SceneDocument scene, bool web, bool verification)
    {
        files.WriteTo(dir, path => !ProjectPath.IsFilm(path));
        WriteBuildDefaults(dir);
        File.WriteAllText(Path.Combine(dir, "Directory.Build.targets"), Starters.Resource("player/BuildInfo.targets"));
        Directory.CreateDirectory(Path.Combine(dir, "lib"));
        File.Copy(typeof(GameScene).Assembly.Location, Path.Combine(dir, "lib", "Duxel.Game.dll"));
        string runtime = Directory.CreateDirectory(Path.Combine(dir, "Runtime")).FullName;
        foreach (string resource in Tool.GetManifestResourceNames())
        {
            if (!resource.StartsWith("player/runtime/", StringComparison.Ordinal)) continue;
            var file = Path.GetFileName(resource);
            if (web && file == "Update.cs") continue;
            if ((web || !verification) && file is "Control.cs" or "PlayProtocol.cs" or "GamePlayTest.cs" or "Verification.cs")
                continue;
            File.WriteAllText(Path.Combine(runtime, file), Starters.Resource(resource));
        }
        foreach (string notice in new[] { "Duxel.Game.LICENSE.txt", "Duxel.Game.NOTICE.txt" })
            File.Copy(Path.Combine(AppContext.BaseDirectory, notice), Path.Combine(dir, notice));
        string thirdParty = Directory.CreateDirectory(Path.Combine(dir, "ThirdParty")).FullName;
        foreach (string license in new[] { "FreeType-FTL", "FreeTypeSharp-LICENSE", "Markdig-LICENSE",
            "Clipper2-LICENSE", "System.IO.Hashing-LICENSE", "System.IO.Hashing-NOTICES" })
            File.Copy(Path.Combine(AppContext.BaseDirectory, "ThirdParty", license + ".txt"), Path.Combine(thirdParty, license + ".txt"));
        var release = files.Files.TryGetValue(GameRelease.Asset, out var config) ? GameRelease.Parse(config) : null;
        string template = web ? "player/web/" : "player/";
        string project = Starters.Resource(template + "Game.csproj.txt")
            .Replace("__VOICE__", VoiceBuild(files, dir, web))
            .Replace("__VERSION__", release?.Version ?? "1.0.0")
            .Replace("__VERIFY__", verification
                ? "<DefineConstants>$(DefineConstants);DUXEL_PLAYER_VERIFICATION</DefineConstants>" : "")
            .Replace("__RUNTIME__", RuntimeVersion).Replace("__PROJECT__", files.Name);
        File.WriteAllText(Path.Combine(dir, "Game.csproj"), project);
        File.WriteAllText(Path.Combine(dir, "Entry.cs"), Starters.Resource(template + "Entry.cs"));
        if (web)
        {
            var site = Directory.CreateDirectory(Path.Combine(dir, "wwwroot")).FullName;
            File.WriteAllText(Path.Combine(site, "index.html"), Starters.Resource(template + "index.html")
                .Replace("__PROJECT__", files.Name)
                .Replace("__ICON__", files.Files.ContainsKey("Assets/game.ico") ? "./game.ico" : "data:,")
                .Replace("__TITLE__", System.Net.WebUtility.HtmlEncode(scene.Name)));
            bool voice = files.Files.ContainsKey(GameVoiceSettings.Asset);
            File.WriteAllText(Path.Combine(site, "game.js"), Starters.Resource(template + "game.js")
                .Replace("/*__VOICE__*/", voice ? Starters.Resource(template + "voice.js") : "")
                .Replace("/*__VOICE_DEVICE__*/", voice ? "voice: voiceDevice()," : "")
                .Replace("/*__VERIFY__*/", verification ? Starters.Resource(template + "verification.js") : ""));
        }
        var source = new StringBuilder("""
            using Duxel.Game;
            using Duxel.Game.Content;
            namespace StudioPlayer;
            internal static partial class Entry
            {
            """).AppendLine();
        // A UTF-8 literal is static data in both the desktop and WASM players.
        // Quote the JSON as a string, including user labels, backslashes and line breaks.
        void EmbedJson(string name, byte[] bytes)
        {
            var literal = JsonSerializer.Serialize(ProjectFiles.Utf8.GetString(bytes));
            source.AppendLine($"    private static ReadOnlySpan<byte> {name} => {literal}u8;");
        }
        EmbedJson("SceneData", CompiledScene.Encode(scene));
        if (web)
            source.AppendLine($"    private const string ReleaseVersion = \"{release?.Version}\";");
        else
            EmbedJson("ReleaseData", config ?? []);
        source.AppendLine($"    private const bool HasGameIcon = {(files.Files.ContainsKey("Assets/game.ico") ? "true" : "false")};");
        source.AppendLine($"    private const string Project = \"{files.Name}\";");
        if (verification) source.AppendLine($"    private const string Revision = \"{files.Revision}\";");
        source.AppendLine("    private static Dictionary<string, Func<SceneNode, GameBehavior>> Bindings() => new()");
        source.AppendLine("    {");
        foreach (var name in scene.Entities.Select(n => n.Behavior).OfType<string>().Distinct(StringComparer.Ordinal))
        {
            // Only simple identifiers verified by ProjectFiles.Validate can reach generated source.
            source.AppendLine($"        [\"{name}\"] = static _ => new global::@{name}(),");
        }
        source.AppendLine("    };").AppendLine("}");
        File.WriteAllText(Path.Combine(dir, "Bindings.g.cs"), source.ToString());
    }

    public static async Task<PlayRun> TestAsync(StudioWorkspace workspace, ProjectFiles files, bool native,
        GameStep[] steps, bool capture, CancellationToken token, string? baseRevision = null)
    {
        GamePlayTest.Validate(steps);
        var build = await BuildTestAsync(workspace, files, native, token, baseRevision);
        var watch = Stopwatch.StartNew();
        var run = ProjectIO.CreateTempSubdirectoryIn(workspace.Output, "test-");
        try
        {
            string input = Path.Combine(run.FullName, "steps.json"), reply = Path.Combine(run.FullName, "report.json");
            string png = Path.Combine(run.FullName, "frame.png");
            File.WriteAllBytes(input, JsonSerializer.SerializeToUtf8Bytes(steps, Json));
            var args = new List<string> { "--test", input, reply };
            if (capture) args.AddRange(["--capture", png]);
            var result = await ChildProcess.RunAsync(build.Executable, args, build.DirectoryPath, 60, token);
            if (result.Code is not (0 or 2) || !File.Exists(reply))
                throw new InvalidOperationException($"Player exited with {result.Code}. {result.Output}");
            StudioWorkspace.CheckEntry(reply);
            if (new FileInfo(reply).Length > 4 * 1024 * 1024) throw new InvalidDataException("Test response exceeds 4 MiB.");
            var report = JsonSerializer.Deserialize<PlayReport>(File.ReadAllBytes(reply), Json);
            if (report?.Revision != build.Revision || report.DynamicCode == native || report.Result == null ||
                report.Result.Observations.Length != steps.Length || report.Result.Passed != (result.Code == 0))
                throw new InvalidDataException("Unexpected player revision, runtime or play-test result.");
            string? image = null;
            if (capture)
            {
                StudioWorkspace.CheckEntry(png);
                var dest = StudioWorkspace.Child(workspace.Output, "captures");
                Directory.CreateDirectory(dest);
                image = Path.Combine(dest, $"{files.Name}-{build.Target}-{Guid.NewGuid():N}.png");
                File.Move(png, image);
            }
            workspace.Read(files.Name, baseRevision ?? files.Revision);
            var runResult = new PlayRun(build, report, image, watch.ElapsedMilliseconds);
            if (baseRevision == null) ProjectSession.RememberFrame(workspace, files, runResult);
            return runResult;
        }
        finally { await run.DeleteWhenReleasedAsync(); }
    }

    private static string Hash(string path)
    {
        using var input = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(input));
    }

    private static string OutputHash(string root)
    {
        var entries = Directory.EnumerateFiles(root, "*", new EnumerationOptions
        {
            RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false
        }).Order(StringComparer.Ordinal);
        var stamp = string.Join('\n', entries.Select(path => Hash(path) + " " + Path.GetRelativePath(root, path)));
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(stamp)));
    }

    [GeneratedRegex(@"^(.+?)\((\d+),(\d+)\):\s*(?:error|warning)\s+(\w+):\s*(.+?)(?:\s+\[.*\])?\s*$",
        RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex DiagnosticPattern();

    private static BuildDiagnostic[] Diagnostics(string log) => DiagnosticPattern().Matches(log)
        .Select(m => new BuildDiagnostic(m.Groups[1].Value.Trim().Replace('\\', '/'), int.Parse(m.Groups[2].Value),
            int.Parse(m.Groups[3].Value), m.Groups[4].Value, m.Groups[5].Value)).Distinct().Take(24).ToArray();
}
