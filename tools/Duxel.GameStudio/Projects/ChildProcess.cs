using System.Diagnostics;
using System.Text;

namespace Duxel.GameStudio.Projects;

internal static class ChildProcess
{
    internal static ProcessStartInfo Redirected(string file, IEnumerable<string> args, string directory)
    {
        var start = new ProcessStartInfo(file)
        {
            WorkingDirectory = directory,
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            RedirectStandardInput = true
        };
        foreach (string arg in args) start.ArgumentList.Add(arg);
        start.Environment["DOTNET_CLI_UI_LANGUAGE"] = "en-US";
        start.Environment["DOTNET_CLI_FORCE_UTF8_ENCODING"] = "true";
        start.Environment["DOTNET_ADD_GLOBAL_TOOLS_TO_PATH"] = "false";
        start.Environment["DOTNET_NOLOGO"] = "1";
        // A source build can carry its matching, unpublished runtime packages next to the editor.
        // Only the player SDK process sees this feed. Leave the user's NuGet configuration intact.
        if (file == "dotnet")
        {
            string local = Path.Combine(AppContext.BaseDirectory, "PlayerPackages");
            if (Directory.Exists(local))
            {
                const string key = "RestoreAdditionalProjectSources";
                start.Environment.TryGetValue(key, out string? sources);
                start.Environment[key] = string.IsNullOrEmpty(sources) ? local : sources + ";" + local;
            }
        }
        return start;
    }

    public static async Task<(int Code, string Output)> RunAsync(string file, IEnumerable<string> args,
        string directory, int seconds, CancellationToken token, Action<string>? onOutput = null)
    {
        var start = Redirected(file, args, directory);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(seconds));
        token.ThrowIfCancellationRequested();
        using var process = Process.Start(start) ?? throw new IOException($"Cannot launch {Path.GetFileName(file)}.");
        process.StandardInput.Close();
        var output = ReadAsync(process.StandardOutput, timeout.Token, onOutput);
        var error = ReadAsync(process.StandardError, timeout.Token);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
            return (process.ExitCode, (await error + "\n" + await output).Trim());
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            token.ThrowIfCancellationRequested();
            throw new TimeoutException($"{Path.GetFileName(file)} timed out after {seconds} seconds.");
        }
    }

    internal static async Task<string> ReadAsync(StreamReader input, CancellationToken token, Action<string>? onOutput = null)
    {
        var text = new StringBuilder();
        var line = onOutput == null ? null : new StringBuilder();
        var buffer = new char[4096];
        int count;
        while ((count = await input.ReadAsync(buffer, token)) != 0)
        {
            if (text.Length < 32768) text.Append(buffer, 0, Math.Min(count, 32768 - text.Length));
            if (line == null) continue;
            for (int i = 0; i < count; i++)
            {
                if (buffer[i] == '\n')
                {
                    if (line.Length < 256) onOutput!(line.ToString().TrimEnd('\r'));
                    line.Clear();
                }
                else if (line.Length < 256) line.Append(buffer[i]);
            }
        }
        return text.ToString();
    }
}
