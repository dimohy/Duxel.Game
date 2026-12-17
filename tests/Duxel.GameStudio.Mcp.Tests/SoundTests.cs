using System.Text.Json.Nodes;
using ModelContextProtocol.Client;

internal static partial class Program
{
    // The test host doubles as the configured provider. No voice engine, GPU or Python is needed.
    private static void SoundFixture(string operation, string input, string output)
    {
        if (operation != "mix") return;
        var film = JsonNode.Parse(File.ReadAllBytes(Path.Join(input, "film.json")))!.AsObject();
        film["audio"] = JsonNode.Parse(File.ReadAllBytes(Path.Join(input, "regions.json")));
        File.WriteAllText(Path.Join(output, "film.json"), film.ToJsonString());
        File.WriteAllText(Path.Join(output, "fx.levels.json"), """{"step":1,"levels":[1,0.75]}""");
    }

    private static async Task SoundTests(McpClient client)
    {
        const string project = "Recording", path = "Film/Assets/regions.json";
        var created = await Call(client, "film_create", new { project, starter = "blank" });
        const string valid = """[{"bus":"Effects","path":"foley/tap.wav","curvePath":"fx.levels.json"}]""";
        var prepared = await Call(client, "game_edit", new
        {
            project, revision = created.Revision(),
            edits = new object[]
            {
                new { path, text = valid },
                new { path = "Film/Assets/foley/tap.wav", base64 = Convert.ToBase64String(
                    Convert.FromHexString("524946462800000057415645666D7420100000000100010080BB000000770100020010006461746104000000FF7F0100")) }
            }
        });
        string revision = prepared.Revision();
        var result = await Call(client, "film_prepare", new { project, revision, operation = "mix" });
        Check(result.Revision() != revision && result.GetProperty("files").GetArrayLength() == 2,
            "Mix existing PCM with a gain envelope without regenerating a WAV");
        revision = result.Revision();
        foreach (string text in new[] {
            "[]", valid.Replace("tap.wav", "missing.wav"), valid.Replace("foley/", "../"),
            valid.Replace("fx.levels", "bad.levels"), valid.Replace("Effects", "All"),
            valid.Replace("}]", ""","start":2147483647}]"""),
            valid.Replace("}]", ""","length":3}]""")
        })
        {
            revision = (await Call(client, "game_edit", new { project, revision, edits = new[] { new { path, text } } })).Revision();
            await Call(client, "film_prepare", new { project, revision, operation = "mix" }, true);
            Check((await Call(client, "game_read", new { project })).Revision() == revision,
                "Reject invalid mix and preserve the last valid edit: " + text);
        }
        await Call(client, "film_prepare", new { project, revision, operation = "voice" }, true);
        await Call(client, "film_prepare", new { project, revision, operation = "score" }, true);
        Check((await Call(client, "game_read", new { project })).Revision() == revision,
            "Voice and score still require a recorded WAV");
    }
}
