using System.Text.Json;
using ModelContextProtocol.Client;

internal static partial class Program
{
    private static async Task SurvivalTests(McpClient client)
    {
        const string project = "Emberwatch";
        var created = await Call(client, "game_create", new { project, starter = "survival" });
        string revision = created.Revision();
        var loss = await Call(client, "game_test", new
        {
            project, revision, steps = new object[]
            {
                new { buttons = "AlternatePointer", x = 640, y = 420 },
                new { x = 640, y = 420, expect = new { wall = 0, supplies = 0 } },
                new { ticks = 5398, expect = new { lost = 1, won = 0 } },
                new { buttons = "Reset", expect = new { lost = 0, elapsed = 0 } },
                new { buttons = "Load", expect = new { loads = 0 } }
            }
        });
        Check(loss.GetProperty("report").GetProperty("result").GetProperty("passed").GetBoolean(),
            "Reject free blocks, lose at dusk, restart and keep test saves isolated");
        await Exercise(client, project, revision, 25, "won", 1);
        var source = await Call(client, "game_read", new { project, paths = new[] { "playtest.json" } });
        var input = JsonSerializer.Deserialize<JsonElement[]>(source.GetProperty("sources").GetProperty("playtest.json").GetString()!)!;
        var skip = input.Take(18).Cast<object>().Append(new { buttons = "Pause", expect = new { elapsed = 4800 } })
            .Append(new { ticks = 600, expect = new { night = 1, supplies = 2 } }).ToArray();
        var fast = await Call(client, "game_test", new { project, revision, steps = skip });
        var shortage = input.Take(18).Cast<object>().Concat(new object[]
        {
            new { buttons = "AlternatePointer", x = 710, y = 420 },
            new { x = 710, y = 420, expect = new { supplies = 2 } },
            new { ticks = 6580, expect = new { lost = 1, won = 0, supplies = 0 } }
        }).ToArray();
        var outOfFuel = await Call(client, "game_test", new { project, revision, steps = shortage });
        Check(new[] { fast, outOfFuel }.All(r => r.GetProperty("report").GetProperty("result").GetProperty("passed").GetBoolean()),
            "Fast-forward at readiness and lose if the third fuel supply is missing");
        if (!_graphics) return;
        int[] captureSteps = [18, 23, 25];
        var original = await Call(client, "game_replay", new { project, revision, captureSteps });
        string baseline = original.GetProperty("baseline").GetString()!;
        string[] images = original.GetProperty("imagePaths").Deserialize<string[]>()!;
        for (int i = 0; i < images.Length; i++)
            File.Copy(images[i], Path.Combine(_workspace, $"watch-{captureSteps[i]}.png"));
        const string path = "Scripts/WatchHud.cs";
        var modified = await Call(client, "game_edit", new { project, revision,
            edits = new[] { new { path, find = "RESCUED AT DAWN", text = "MISSED THE BOAT" } } });
        var result = await Call(client, "game_replay", new { project, revision = modified.Revision(), captureSteps, baseline }, true);
        var diff = result.GetProperty("differences").EnumerateArray().Single();
        Check(diff.GetProperty("step").GetInt32() == 25 && diff.GetProperty("field").GetString() == "pixels" &&
            result.GetProperty("mismatches").GetArrayLength() == 0, "Detect a visual-only change on the victory screen");
        var restored = await Call(client, "game_apply", new { project, revision = modified.Revision(),
            edits = new[] { new { path, find = "MISSED THE BOAT", text = "RESCUED AT DAWN" } } });
        var correct = await Call(client, "game_replay", new { project, revision = restored.Revision(), captureSteps, baseline });
        Check(correct.GetProperty("passed").GetBoolean() && restored.Revision() == revision,
            "Restore Emberwatch through MCP and compare the day, night and victory frames");
    }
}
