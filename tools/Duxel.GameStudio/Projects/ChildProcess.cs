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
        return start;
    }

    public static async Task<(int Code, string Output)> RunAsync(string file, IEnumerable<string> args,
        string directory, int seconds, CancellationToken token)
    {
        var start = Redirected(file, args, directory);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(seconds));
        token.ThrowIfCancellationRequested();
        using var process = Process.Start(start) ?? throw new IOException($"Cannot launch {Path.GetFileName(file)}.");
        process.StandardInput.Close();
        var output = ReadAsync(process.StandardOutput, timeout.Token);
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

    internal static async Task<string> ReadAsync(StreamReader input, CancellationToken token)
    {
        var text = new StringBuilder();
        var buffer = new char[4096];
        int count;
        while ((count = await input.ReadAsync(buffer, token)) != 0)
            if (text.Length < 32768) text.Append(buffer, 0, Math.Min(count, 32768 - text.Length));
        return text.ToString();
    }
}
