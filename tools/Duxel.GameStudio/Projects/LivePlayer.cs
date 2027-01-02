using System.Diagnostics;
using System.Text.Json;
using Duxel.Game;
using StudioPlayer;

namespace Duxel.GameStudio.Projects;

/// <summary>A trusted child owns all mutable game state. Never reuse a user's saves, even across two sessions.</summary>
internal sealed class LivePlayer : IAsyncDisposable
{
    private readonly StudioWorkspace _workspace;
    private readonly DirectoryInfo _run;
    private readonly Process _child;
    private readonly Task<string> _errors;
    public PlayerBuild Build { get; }
    public bool Graphics { get; }
    public bool Running { get; private set; }
    public bool Finished { get; private set; }
    public string Id { get; } = Guid.NewGuid().ToString("N");

    public LivePlayer(StudioWorkspace workspace, PlayerBuild build, bool graphics)
    {
        if (!workspace.AllowCode) throw new InvalidOperationException("Play requires --allow-code.");
        _workspace = workspace;
        Build = build;
        Graphics = graphics;
        _run = ProjectIO.CreateTempSubdirectoryIn(workspace.Output, "play-");
        try
        {
            var args = new List<string> { "--control", _run.FullName };
            if (graphics) args.Add("--graphics");
            var start = ChildProcess.Redirected(build.Executable, args, build.DirectoryPath);
            start.StandardInputEncoding = new System.Text.UTF8Encoding(false);
            _child = Process.Start(start) ?? throw new IOException("Cannot start the game.");
            _errors = ChildProcess.ReadAsync(_child.StandardError, CancellationToken.None);
        }
        catch { _run.Delete(true); throw; }
    }

    public async Task<(PlayResponse Response, string? Image)> SendAsync(string action, GameStep[]? steps,
        bool capture, CancellationToken token, GameButtons held = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        try
        {
            var request = new PlayRequest(action, steps, capture, held);
            var json = JsonSerializer.Serialize(request, JsonSerializerOptions.Web);
            await _child.StandardInput.WriteLineAsync(json.AsMemory(), timeout.Token);
            await _child.StandardInput.FlushAsync(timeout.Token);
            var line = await _child.StandardOutput.ReadLineAsync(timeout.Token);
            if (line == null)
                throw new InvalidOperationException("Player closed. " + (await _errors.WaitAsync(timeout.Token)).Trim());
            if (line.Length > 4 * 1024 * 1024) throw new InvalidDataException("Player response exceeds 4 MiB.");
            var response = JsonSerializer.Deserialize<PlayResponse>(line, JsonSerializerOptions.Web);
            if (response?.Revision != Build.Revision || response.DynamicCode != (Build.Target == "managed") ||
                response.Result?.Observations is not { Length: > 0 } observations ||
                (observations.Length != (steps?.Length ?? 1) && !(response.CaptureUnavailable && observations.Length == 1)) ||
                response.Result.Mismatches == null || (response.PixelHash != null) != (capture && !response.CaptureUnavailable) ||
                (response.CaptureUnavailable && (!capture || !Graphics)))
                throw new InvalidDataException("Unexpected player, observations or capture.");
            Running = response.Running;
            Finished = response.Result.Observations[^1].Finished;
            string? image = null;
            if (response.PixelHash != null)
            {
                var source = StudioWorkspace.Child(_run.FullName, "frame.png");
                var dest = StudioWorkspace.Child(_workspace.Output, "captures");
                Directory.CreateDirectory(dest);
                image = Path.Combine(dest, $"{Id}-{Guid.NewGuid():N}.png");
                File.Move(source, image);
            }
            return (response, image);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException("No response from the game after 60 seconds.");
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            // EOF is also the normal shutdown signal if the MCP connection disappears.
            try { _child.StandardInput.Close(); }
            catch (IOException) when (_child.HasExited) { }
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            try { await _child.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException)
            {
                if (!_child.HasExited) _child.Kill(entireProcessTree: true);
                await _child.WaitForExitAsync();
            }
        }
        finally
        {
            _child.Dispose();
            await _run.DeleteWhenReleasedAsync();
        }
    }
}
