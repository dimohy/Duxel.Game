using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

internal static partial class Program
{
    [DllImport("user32.dll")]
    private static extern bool ShowWindowAsync(nint window, int command);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(nint window);

    private static async Task MinimizedPlayerTests(string output)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Requires a Windows desktop.");
        const string project = "WindowProbe";
        await using var client = await Connect(true);
        var revision = (await Call(client, "game_create", new { project })).Revision();
        // Hold one explicit update so minimization happens after the command has started,
        // but before the requested frame can be presented.
        var key = "DuxelProbe" + Guid.NewGuid().ToString("N");
        using var entered = new EventWaitHandle(false, EventResetMode.AutoReset, key);
        using var proceed = new EventWaitHandle(false, EventResetMode.AutoReset, key + "Done");
        revision = (await Call(client, "game_edit", new
        {
            project, revision, edits = new[] { new { path = "Scripts/Game.cs", find = "_ticks++;", text = $$"""
                _ticks++;
                if (OperatingSystem.IsWindows() && input.IsDown(GameButtons.Secondary))
                {
                    using var entered = EventWaitHandle.OpenExisting("{{key}}");
                    using var proceed = EventWaitHandle.OpenExisting("{{key}}Done");
                    entered.Set();
                    if (!proceed.WaitOne(5000)) throw new TimeoutException();
                }
                """ } }
        })).Revision();
        var start = await Call(client, "game_play", new { project, revision, action = "start", graphics = true, native = _native });
        string session = start.GetProperty("session").GetString()!;
        string file = Directory.EnumerateFiles(Path.Combine(_workspace, ".duxel", project), project + ".exe",
            SearchOption.AllDirectories).Single(p => Path.GetFileName(Path.GetDirectoryName(p)) == "out");
        using var player = Process.GetProcessesByName(project).Single(p => string.Equals(p.MainModule?.FileName,
            file, StringComparison.OrdinalIgnoreCase));
        _ = player.Handle; // Keep the exit code available after stop.
        // The first command can return before the platform shows its first frame.
        var opening = Stopwatch.StartNew();
        while (player.MainWindowHandle == 0 && opening.ElapsedMilliseconds < 3000)
        {
            await Task.Delay(25);
            player.Refresh();
        }
        var window = player.MainWindowHandle;
        Check(window != 0, "Locate the player in the test workspace");
        var timings = new List<object>();
        static long Tick(JsonElement r) => r.GetProperty("result").GetProperty("observations")[0].GetProperty("tick").GetInt64();
        async Task SetMinimized(bool minimized)
        {
            if (!ShowWindowAsync(window, minimized ? 7 : 9)) throw new InvalidOperationException("Cannot change window state.");
            var timer = Stopwatch.StartNew();
            while (IsIconic(window) != minimized && timer.ElapsedMilliseconds < 2000) await Task.Delay(10);
            Check(IsIconic(window) == minimized, minimized ? "Minimize the player" : "Restore the player");
        }
        async Task<JsonElement> Send(string action, bool capture = false, bool error = false)
        {
            bool minimized = IsIconic(window);
            var timer = Stopwatch.StartNew();
            var reply = Call(client, "game_play", new { project, revision, session, action, capture }, error, capture && !error);
            if (minimized && await Task.WhenAny(reply, Task.Delay(1000)) != reply)
            {
                Console.WriteLine($"{action} still waiting after {timer.ElapsedMilliseconds} ms while minimized");
                if (!player.HasExited) await SetMinimized(false);
            }
            var state = await reply;
            double ms = timer.Elapsed.TotalMilliseconds;
            long? tick = state.TryGetProperty("result", out _) ? Tick(state) : null;
            timings.Add(new { action, capture, minimized, ms, tick });
            Console.WriteLine($"{action} minimized={minimized} capture={capture} {ms:F2} ms tick={tick}");
            if (minimized) Check(ms < 1000 && (action == "stop" || IsIconic(window)), action + " responds while minimized");
            return state;
        }
        try
        {
            await Send("resume");
            await Task.Delay(200);
            await SetMinimized(true);
            await Task.Delay(150);
            var first = await Send("inspect");
            var cpu = player.TotalProcessorTime;
            await Task.Delay(1200);
            double idleMs = (player.TotalProcessorTime - cpu).TotalMilliseconds;
            Console.WriteLine($"Idle CPU {idleMs:F2} ms over 1200 ms");
            Check(idleMs < 120, "Wait for commands while minimized");
            var paused = await Send("pause");
            Check(!paused.GetProperty("running").GetBoolean() && Tick(paused) == Tick(first), "Freeze the simulation while hidden");
            var denied = await Send("step", capture: true, error: true);
            Check(denied.ToString().Contains("minimized", StringComparison.OrdinalIgnoreCase) &&
                Tick(await Send("inspect")) == Tick(paused), "Reject a hidden capture before stepping without closing the session");
            var stepped = await Send("step");
            Check(Tick(stepped) == Tick(paused) + 1, "Explicit steps still run");
            await Send("resume");
            await Task.Delay(600);
            Check(Tick(await Send("inspect")) == Tick(stepped), "Resume does not run the clock while hidden");
            var restoring = Stopwatch.StartNew();
            await SetMinimized(false);
            await Task.Delay(120);
            var restored = await Send("pause");
            long ticks = Tick(restored) - Tick(stepped);
            Check(ticks > 0 && ticks <= Math.Ceiling(restoring.Elapsed.TotalSeconds * 60) + 1, "Restore without catching up lost time");
            await Send("inspect", capture: true);
            var inFlight = Call(client, "game_play", new
            {
                project, revision, session, action = "step", steps = new[] { new { buttons = "Secondary" } }, capture = true
            }, error: true);
            try
            {
                Check(entered.WaitOne(3000), "Reach the update of a capture request");
                await SetMinimized(true);
            }
            finally { proceed.Set(); }
            var interrupted = await inFlight.WaitAsync(TimeSpan.FromSeconds(1));
            Check(interrupted.GetProperty("error").GetString()!.Contains("minimized", StringComparison.OrdinalIgnoreCase)
                && Tick(interrupted) == Tick(restored) + 1 && Tick(await Send("inspect")) == Tick(interrupted),
                "Report the completed step when minimization interrupts its capture");
            await SetMinimized(false);
            await Send("inspect", capture: true);
            await SetMinimized(true);
            await Task.Delay(150);
            await Send("stop");
            Check(player.WaitForExit(1000) && player.ExitCode == 0, "Stop by EOF without killing the player");
            File.WriteAllText(Path.Combine(output, "results.json"), JsonSerializer.Serialize(new
                { checks = Checks, native = _native, idleMs, timings, player.ExitCode }, Json));
        }
        finally
        {
            if (!player.HasExited && IsIconic(window)) await SetMinimized(false);
        }
    }
}
