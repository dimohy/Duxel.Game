using System.Text.Json;
using ModelContextProtocol.Client;

internal static partial class Program
{
    private static async Task RecoveryTests(McpClient client)
    {
        const string project = "Drift";
        string revision = (await Call(client, "game_read", new { project })).Revision();
        var firstBuild = await Call(client, "game_build", new { project, revision });
        var repeat = await Call(client, "game_build", new { project, revision });
        await CheckCache(client, project, revision, firstBuild, repeat);
        Check(!firstBuild.GetProperty("cached").GetBoolean() && !firstBuild.GetProperty("verification").GetBoolean() &&
            repeat.GetProperty("cached").GetBoolean() &&
            firstBuild.GetProperty("directoryPath").GetString() == repeat.GetProperty("directoryPath").GetString(),
            "Only another production build can satisfy a production cache lookup");

        async Task Invalid(object[] edits) => await Call(client, "game_edit", new { project, revision, edits }, true);
        await Invalid([new { path = "scene.yaml", text = "scene: Missing\nentities: [{name: Pilot, behavior: Fly}]" }]);
        await Invalid([new { path = "Scripts/Extra.cs", text = "// valid" },
            new { path = "Scripts/Game.cs", find = "no-such-symbol", text = "fail" }]);
        await Invalid([new { path = "Scripts/Game.cs", delete = true }]);
        await Invalid([new { path = "playtest.json", text = """[{"buttons":"Primray"}]""" }]);
        await Invalid([new { path = "playtest.json", text = """[{"etypos":1}]""" }]);
        await Invalid([new { path = "Assets/../scene.yaml", text = "fail" }]);
        await Invalid([new { path = "Game.csproj", text = "fail" }]);
        await Invalid([new { path = "Scripts/CON.cs", text = "fail" }]);
        await Invalid([new { path = "Assets/World.dxv", base64 = "AA==" }]);
        var unchanged = await Call(client, "game_read", new { project });
        Check(unchanged.Revision() == revision && !File.Exists(Path.Combine(_workspace, project, "Scripts", "Extra.cs")),
            "Reject invalid batches, missing bindings and invalid paths without partial writes");

        var broken = await Call(client, "game_edit", new
        {
            project, revision, edits = new[] { new { path = "Scripts/Game.cs", find = "_ticks +=", text = "nonExistentCounter +=" } }
        });
        revision = broken.Revision();
        var failed = await Call(client, "game_build", new { project, revision }, true);
        var diag = failed.GetProperty("diagnostics").EnumerateArray()
            .First(d => d.GetProperty("code").GetString() == "CS0103");
        string file = diag.GetProperty("file").GetString()!;
        if (file != "Scripts/Game.cs") throw new InvalidDataException($"Unexpected source path in {diag.GetRawText()}");
        Check(failed.GetProperty("code").GetString() == "build_failed" && file == "Scripts/Game.cs" &&
            diag.GetProperty("line").GetInt32() > 0 && diag.GetProperty("column").GetInt32() > 0 &&
            diag.GetProperty("code").GetString() == "CS0103", "C# diagnostics identify the file, line, column and compiler code");
        var source = (await Call(client, "game_read", new { project, paths = new[] { file } }))
            .GetProperty("sources").GetProperty(file).GetString()!;
        string line = source.Split('\n')[diag.GetProperty("line").GetInt32() - 1];
        var fixedGame = await Call(client, "game_edit", new
        {
            project, revision, edits = new[] { new { path = file, find = line, text = line.Replace("nonExistentCounter", "_ticks") } }
        });
        revision = fixedGame.Revision();
        Check(revision == unchanged.Revision(), "Repair only the reported line and recover the previous revision");
        var incorrect = await Call(client, "game_test", new
        {
            project, revision, steps = new[] { new { ticks = 2, expect = new { ticks = 99 } } }
        }, true);
        Check(incorrect.GetProperty("report").GetProperty("result").GetProperty("mismatches")[0]
                .GetProperty("actual").GetInt32() == 2, "Return observed values on failed assertions");
        var passed = await Call(client, "game_test", new
        {
            project, revision, steps = new[] { new { ticks = 2, expect = new { ticks = 2 } } }
        });
        var testBuild = passed.GetProperty("build");
        Check(passed.GetProperty("report").GetProperty("result").GetProperty("passed").GetBoolean() &&
            testBuild.GetProperty("verification").GetBoolean() && testBuild.GetProperty("cached").GetBoolean() &&
            testBuild.GetProperty("directoryPath").GetString() != firstBuild.GetProperty("directoryPath").GetString(),
            "Fresh verification session after a failed assertion uses the isolated test build");
        await Call(client, "game_test", new { project, revision, steps = new[] { new { buttons = "Rgith" } } }, true);

        var unicode = await Call(client, "game_apply", new
        {
            project, revision, edits = new[] { new { path = "Scripts/사과 나무.cs", text = "class 나무 { 잘못된형식 X; }" } }
        }, true);
        var problem = unicode.GetProperty("diagnostics")[0];
        Check(problem.GetProperty("file").GetString() == "Scripts/사과 나무.cs" &&
            problem.GetProperty("message").GetString()!.Contains("잘못된형식"), "Preserve non-ASCII filenames and compiler diagnostics");
        var rejected = await Call(client, "game_test", new { project, revision, steps = new[] { new { command = "회전" } } }, true);
        Check(rejected.GetProperty("message").GetString()!.Contains("회전"), "Preserve script errors from a failed player process");

        var path = Path.Combine(_workspace, project, "Scripts", "Extra.cs");
        await File.WriteAllTextAsync(path, "// saved in the editor");
        var stale = await Call(client, "game_build", new { project, revision }, true);
        Check(stale.GetProperty("code").GetString() == "revision_conflict" && stale.Revision() != revision,
            "External editor changes invalidate old builds");
    }
}
