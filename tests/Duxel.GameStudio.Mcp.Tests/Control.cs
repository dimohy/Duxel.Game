using System.Text.Json;
using ModelContextProtocol.Client;

internal static partial class Program
{
    private static async Task CaptureTests(McpClient client, string project, string revision, bool native)
    {
        var start = await Call(client, "game_play", new { project, revision, action = "start", graphics = true, native });
        string session = start.GetProperty("session").GetString()!;
        var shot = await Call(client, "game_play", new { project, revision, session, action = "step", capture = true,
            steps = new[] { new { ticks = 40, buttons = "Secondary" }, new { ticks = 9, buttons = "Primary" } } }, image: true);
        var metrics = shot.GetProperty("metrics");
        Console.WriteLine($"Capture metrics {metrics.GetRawText()}");
        Check(shot.GetProperty("objects")[0].GetProperty("name").GetString() == "Landing" &&
            shot.GetProperty("result").GetProperty("observations")[1].GetProperty("state").GetProperty("grounded").GetInt32() == 0 &&
            metrics.GetProperty("drawCalls").GetInt32() > 0 && metrics.GetProperty("managedBytes").GetInt64() > 0 &&
            metrics.GetProperty("framesPerSecond").GetDouble() > 0,
            "Observe a jump, scene position, presentation rate, managed memory and draw calls");
        await Call(client, "game_play", new { project, revision, session, action = "resume", buttons = "Next" });
        await Task.Delay(120);
        await Call(client, "game_play", new { project, revision, session, action = "input" });
        var pause = await Call(client, "game_play", new { project, revision, session, action = "pause" });
        Check(pause.GetProperty("result").GetProperty("observations")[0].GetProperty("state").GetProperty("material").GetInt32() == 2,
            "Hold and release a real-time input in the graphics player");
        await Call(client, "game_play", new { project, revision, session, action = "stop" });
        int[] captureSteps = [2, 4, 10];
        var run = await Call(client, "game_replay", new { project, revision, captureSteps, native });
        var frames = run.GetProperty("frames").EnumerateArray().ToArray();
        Check(frames.Select(f => f.GetProperty("step").GetInt32()).SequenceEqual(captureSteps) &&
            frames.Select(f => f.GetProperty("pixelHash").GetString()).Distinct().Count() == 3 &&
            run.GetProperty("observations").GetArrayLength() == 11, "Capture removal, undo and jump before the final reset");
        var baseline = run.GetProperty("baseline").GetString();
        var replay = await Call(client, "game_replay", new { project, revision, captureSteps, native, baseline });
        Check(replay.GetProperty("passed").GetBoolean(), "Reproduce all observed values and exact intermediate pixels");
    }

    private static async Task ControlTests(McpClient client)
    {
        const string project = "Station";
        string revision = (await Call(client, "game_create", new { project })).Revision();
        var start = await Call(client, "game_play", new { project, revision, action = "start" });
        string session = start.GetProperty("session").GetString()!;
        static int Tick(JsonElement r) => r.GetProperty("result").GetProperty("observations")[0].GetProperty("tick").GetInt32();
        Task<JsonElement> Play(string action, bool error = false) =>
            Call(client, "game_play", new { project, revision, session, action }, error);
        Check(Tick(start) == 0 && Tick(await Play("step")) == 1 && Tick(await Play("inspect")) == 1,
            "Inspect, step once, and stay frozen on the same tick");
        await Call(client, "game_play", new { project, revision, action = "step", session = "unknown" }, true);
        await Call(client, "game_play", new { project, revision, session, action = "step", steps = new[] { new { ticks = 0 } } }, true);
        Check(Tick(await Play("inspect")) == 1, "Reject invalid input and unrelated sessions without changing state");
        await Play("resume");
        await Play("step", true);
        await Task.Delay(120);
        var paused = await Play("pause");
        Check(Tick(paused) > 1 && Tick(await Play("inspect")) == Tick(paused), "Real-time resume, pause and observe");
        await Play("stop");
        await Play("inspect", true);
        var replay = await Call(client, "game_replay", new { project, revision });
        var baseline = replay.GetProperty("baseline").GetString();
        await Call(client, "game_replay", new { project, revision, baseline, steps = new[] { new { ticks = 5 } } }, true);
        await Call(client, "game_replay", new { project, revision, captureSteps = new[] { 0 } }, true);
        await Call(client, "game_replay", new { project, revision, baseline });
        session = (await Call(client, "game_play", new { project, revision, action = "start" })).GetProperty("session").GetString()!;
        var edit = await Call(client, "game_edit", new { project, revision,
            edits = new[] { new { path = "Scripts/Game.cs", find = "_ticks++;", text = "_ticks += 2;" } } });
        Check((await Play("inspect", true)).GetProperty("code").GetString() == "revision_conflict",
            "Reject stale observation but allow closing the original player");
        await Play("stop");
        string changed = edit.Revision();
        var diff = await Call(client, "game_replay", new { project, revision = changed, baseline }, true);
        Check(diff.GetProperty("differences")[0].GetProperty("field").GetString() == "state.ticks" &&
            diff.GetProperty("mismatches").GetArrayLength() == 1, "Report changed state and failed assertions separately");
        var fixedGame = await Call(client, "game_apply", new { project, revision = changed,
            edits = new[] { new { path = "Scripts/Game.cs", find = "_ticks += 2;", text = "_ticks++;" } } });
        var restored = await Call(client, "game_replay", new { project, revision = fixedGame.Revision(), baseline });
        Check(restored.GetProperty("passed").GetBoolean(), "Correct the script and reproduce the original baseline");
    }
}
