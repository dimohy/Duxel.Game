using System.Diagnostics;
using System.Text.Json;
using ModelContextProtocol.Client;

internal static partial class Program
{
    private static async Task FilmEditorTests(McpClient client, string output)
    {
        const string project = "EditFilm", source = "Film/Assets/dialogue.txt";
        string initial = (await Call(client, "film_create", new { project, starter = "blank" })).Revision();
        string revision = (await Call(client, "game_edit", new
        {
            project, revision = initial, edits = new[] { new { path = source, text = "잠깐, 우산을 펴요.\n두 번째 줄입니다." } }
        })).Revision();
        string projectPath = Path.Combine(_workspace, project);
        string textPath = Path.Join(projectPath, source);
        var cut = new { source, find = "잠깐, ", replace = "" };
        var tint = new { source = "Film/Assets/film.json", find = "#15233a", replace = "#354e7c" };

        async Task<string> Launch(string key, string revision, object[] steps, string? error = null, bool trust = true)
        {
            string folder = Path.Join(output, "desktop-" + key);
            string file = folder + ".json";
            File.WriteAllText(file, JsonSerializer.Serialize(new { revision, steps }, Json));
            bool dll = _studio.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
            var start = new ProcessStartInfo(dll ? "dotnet" : _studio)
            {
                UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true, CreateNoWindow = true
            };
            if (dll) start.ArgumentList.Add(_studio);
            foreach (var arg in new[] { "--project", projectPath, "--verify", folder, "--film-check", file })
                start.ArgumentList.Add(arg);
            if (trust) start.ArgumentList.Add("--allow-code");
            using var process = Process.Start(start) ?? throw new InvalidOperationException("Unable to start Studio.");
            var stderr = process.StandardError.ReadToEndAsync();
            var stdout = process.StandardOutput.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            try { await process.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException)
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
                throw;
            }
            string log = await stdout + await stderr;
            File.WriteAllText(folder + ".log", log);
            if (process.ExitCode != (error == null ? 0 : 1) || error != null && !log.Contains(error, StringComparison.Ordinal))
                throw new InvalidDataException($"Unexpected result in {key}. {log}");
            return folder;
        }

        await Launch("trust", revision, [cut], "--allow-code", false);
        await Launch("stale", initial, [cut], "displayed revision");
        await Launch("missing", revision, [cut, new { source, find = "없는 문장", replace = "다른 문장" }], "exactly one");
        await Launch("invalid", revision, [cut, tint, new { source = tint.source, find = "\"frames\": 72", replace = "\"frames\": 2" }], "frame ranges");
        Check((await Call(client, "game_read", new { project })).Revision() == revision &&
              File.ReadAllText(textPath).StartsWith("잠깐, ", StringComparison.Ordinal),
              "Missing trust, stale revision and invalid later edits leave the first source intact");

        string folder = await Launch("edit", revision, [cut, tint, new { action = "Preview", frame = 7 }]);
        var latest = await Call(client, "game_read", new { project });
        Check(latest.Revision() != revision && File.ReadAllText(textPath) == "우산을 펴요.\n두 번째 줄입니다." &&
              File.ReadAllText(Path.Join(projectPath, tint.source)).Contains("#354e7c", StringComparison.Ordinal),
              "Reopen a saved deletion and a timeline change through the desktop editor");
        var preview = await Call(client, "film_preview", new { project, revision = latest.Revision(), frame = 7 }, image: true);
        using var receipt = JsonDocument.Parse(File.ReadAllBytes(Path.Join(folder, "03-Preview.json")));
        var desktop = receipt.RootElement;
        Check(desktop.Revision() == latest.Revision() && desktop.GetProperty("frame").GetInt32() == 7 &&
              new FileInfo(Path.Join(folder, "03-Preview.png")).Length > 0 &&
              File.ReadAllBytes(desktop.GetProperty("output").GetProperty("image").GetString()!)
                  .SequenceEqual(File.ReadAllBytes(preview.GetProperty("imagePath").GetString()!)),
              "The desktop preview and MCP return the same image for the saved revision");
    }
}