using System.ComponentModel;
using Duxel.Game;
using Duxel.GameStudio.Projects;
using ModelContextProtocol.Protocol;

namespace Duxel.GameStudio.Mcp;

internal sealed partial class StudioMcp
{
    private readonly SemaphoreSlim _playLock = new(1);
    private LivePlayer? _player;
    private string? _project;

    private async ValueTask ClosePlayer()
    {
        var player = _player;
        _player = null;
        _project = null;
        if (player != null) await player.DisposeAsync();
    }

    [Description("""
        Control one persistent trusted player per MCP connection. action=start opens paused (graphics=true for
        screenshots, native=true for NativeAOT). Pass the returned session ID, project and revision on later calls.
        step advances one tick or the supplied game_test steps while paused. resume runs in real time;
        pass buttons on resume or input to hold comma-separated actions (omit to release). pause freezes,
        inspect reads without stepping, stop closes. capture=true on a paused graphics player returns
        the PNG. While minimized the clock stops, commands still work and capture returns an error
        with the current state. Restore before capturing. Reports script state, scene world positions
        and recent rendering metrics. Stop before editing.
        """)]
    private async Task<CallToolResult> Play(string project, string revision, string action, string? session = null,
        GameStep[]? steps = null, bool graphics = false, bool native = false, bool capture = false,
        string? buttons = null, CancellationToken cancellationToken = default)
    {
        await _playLock.WaitAsync(cancellationToken);
        try
        {
            if (action is not ("start" or "step" or "inspect" or "resume" or "input" or "pause" or "stop"))
                throw new ArgumentException("Use start, step, inspect, resume, input, pause or stop.");
            if (buttons != null && action is not ("input" or "resume"))
                throw new ArgumentException("Use buttons on input or resume, or supply steps for step.");
            var held = GamePlayTest.ParseButtons(buttons);
            if (action == "step") GamePlayTest.Validate(steps ??= [new()]);
            else if (steps != null) throw new ArgumentException("Only step accepts inputs.");
            if (action == "start")
            {
                if (_player != null) throw new InvalidOperationException("Stop the previous player first.");
                if (session != null || (capture && !graphics))
                    throw new ArgumentException("Omit session on start. Set graphics=true to capture.");
            }
            else
            {
                if (_player == null || session != _player.Id || project != _project || revision != _player.Build.Revision)
                    throw new ArgumentException("Unknown play session, project or revision.");
                if (graphics || native) throw new ArgumentException("Only start selects graphics and native.");
                if (capture && (!_player.Graphics || action is "resume" or "stop" || (_player.Running && action != "pause")))
                    throw new ArgumentException("Capture requires a paused graphics player.");
                if (action == "stop")
                {
                    await ClosePlayer();
                    return Reply(new { session, stopped = true });
                }
                if (action == "input" && !_player.Running) throw new InvalidOperationException("Resume before input.");
                if (action == "step" && _player.Running) throw new InvalidOperationException("Pause before stepping.");
                if (_player.Finished && action is "step" or "resume") throw new InvalidOperationException("The game ended.");
            }

            return await Run(project, revision, async files =>
            {
                if (action == "start")
                {
                    var build = await PlayerCompiler.BuildTestAsync(workspace, files, native, cancellationToken);
                    _player = new(workspace, build, graphics);
                    _project = project;
                }
                var player = _player!;
                try
                {
                    var (state, imagePath) = await player.SendAsync(action == "start" ? "inspect" : action,
                        steps, capture, cancellationToken, held);
                    workspace.Read(project, revision);
                    if (state.CaptureUnavailable)
                        return Reply(new
                        {
                            session = player.Id, project, state.Revision, state.Running, state.Result, player.Build.BuildInfo, player.Build.Sha256,
                            error = "Cannot capture a minimized player. Restore its window before capturing."
                        }, true);
                    return Reply(new
                    {
                        session = player.Id, project, player.Graphics, player.Build.Target, state.Revision, state.DynamicCode,
                        state.Running, state.Result, state.Objects, state.ObjectCount, state.Metrics, state.PixelHash,
                        state.Width, state.Height, imagePath, player.Build.BuildInfo, player.Build.Sha256
                    }, !state.Result.Passed, imagePath);
                }
                catch { await ClosePlayer(); throw; }
            });
        }
        catch (Exception e) when (Expected(e)) { return Failure(e); }
        finally { _playLock.Release(); }
    }
}
