using System.Text.Json;
using ModelContextProtocol.Client;

internal static partial class Program
{
    // Write a game from a blank project, using neither of the bundled games' rules.
    private static async Task CandidateTests(McpClient client)
    {
        const string project = "Orchard";
        const string path = "Scripts/Game.cs";
        const string source = """
            using Duxel.Core;
            using Duxel.Game;

            public sealed class Game : GameScript
            {
                private int trees = 1, apples;
                private long plots;
                public override void Start()
                {
                    using var file = File.OpenRead(Path.Combine(AssetDirectory, "World.dxv"));
                    plots = VoxelWorld.Load(file).BlockCount;
                }
                public override void Command(string command)
                {
                    switch (command)
                    {
                        case "plant" when apples >= 2: trees++; apples -= 2; break;
                        case "harvest": apples += trees; break;
                        default: base.Command(command); break;
                    }
                }

                public override bool Update(GameTick tick, GameInput input)
                {
                    if (input.WasPressed(GameButtons.Primary)) Command("harvest");
                    if (input.WasPressed(GameButtons.Secondary) && apples >= 2) Command("plant");
                    return true;
                }

                public override void Observe(IDictionary<string, double> state)
                {
                    state["apples"] = apples;
                    state["trees"] = trees;
                    state["plots"] = plots;
                }

                public override void Draw(UiImmediateContext ui, UiRect viewport)
                {
                    ui.GetWindowDrawList().AddRectFilled(viewport, new UiColor(22, 54, 52), ui.WhiteTextureId);
                    ui.DrawTextAligned(viewport, $"Trees {trees}   Apples {apples}   Space to harvest   X to plant",
                        new UiColor(255, 214, 153), UiItemHorizontalAlign.Center, UiItemVerticalAlign.InkCenter, 28);
                }
            }
            """;
        var created = await Call(client, "game_create", new { project });
        string revision = created.Revision();
        var palette = new[] { new { top = "#6ED89C", side = "#975438" } };
        var blocks = new[] { new { x = -4, y = 0, z = -4, width = 8, depth = 8, material = 1 } };
        object[] steps =
        [
            new { command = "harvest", ticks = 16, expect = new { apples = 1, plots = 64 } },
            new { buttons = "Primary", ticks = 2, expect = new { apples = 2 } },
            new { command = "plant", expect = new { trees = 2, apples = 0 } },
            new { buttons = "Primary", expect = new { apples = 2 } },
            new { buttons = "Secondary", expect = new { trees = 3, apples = 0 } }
        ];
        object[] edits = [new { path, text = source }, new { path = "scene.yaml", find = project, text = "Sunrise" },
            new { path = "playtest.json", text = JsonSerializer.Serialize(steps, Json) }];
        var broken = await Call(client, "game_apply", new
        {
            project, revision, steps, edits = new[] { new { path, text = source.Replace("trees++;", "missing++;") } }
        }, true);
        Check(broken.GetProperty("code").GetString() == "build_failed" &&
            (await Call(client, "game_read", new { project })).Revision() == revision,
            "Keep the current source after a rejected C# candidate");
        await Call(client, "game_apply", new { project, revision, edits, steps = new[] { new { ticks = 2 } } }, true);
        var rejected = await Call(client, "game_apply", new
        {
            project, revision, edits, palette, blocks, native = _native, steps = new[] { new { command = "harvest", expect = new { apples = 50 } } }
        }, true);
        Check(!rejected.GetProperty("applied").GetBoolean() && rejected.GetProperty("code").GetString() == "test_failed" &&
            rejected.Revision() == revision && (await Call(client, "game_read", new { project })).Revision() == revision,
            "Keep the original scene, code and assets when a candidate fails an expectation");
        var applied = await Call(client, "game_apply", new { project, revision, edits, palette, blocks, native = _native, capture = _graphics }, image: _graphics);
        var saved = await Call(client, "game_read", new { project, paths = new[] { path } });
        Check(applied.GetProperty("applied").GetBoolean() && applied.GetProperty("build").GetProperty("cached").GetBoolean() &&
            applied.GetProperty("report").GetProperty("dynamicCode").GetBoolean() != _native &&
            applied.Revision() != revision && applied.Revision() == saved.Revision() &&
            saved.GetProperty("scene").GetProperty("name").GetString() == "Sunrise" &&
            saved.GetProperty("sources").GetProperty(path).GetString() == source,
            "Retest the same build with game commands and real actions before committing both files");
        var area = await Call(client, "game_voxels", new { project, x = -4, y = 0, z = -4, width = 8, depth = 8 });
        var resultPalette = area.GetProperty("palette")[0];
        Check(area.GetProperty("cells").EnumerateArray().All(n => n.GetInt32() == 1) &&
            area.GetProperty("chunkCount").GetInt32() == 4 && resultPalette.GetProperty("top").GetString() == "#6ED89C" &&
            resultPalette.GetProperty("bottom").GetString() == "#975438", "Create a custom DXV world across four chunks from a blank project");
        var conflict = await Call(client, "game_apply", new { project, revision, edits, steps }, true);
        Check(conflict.GetProperty("code").GetString() == "revision_conflict", "Refuse to overwrite a committed candidate");
        await Exercise(client, project, applied.Revision(), 5, "trees", 3);
    }
}
