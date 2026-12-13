using System.Numerics;
using Duxel.Game;
using Duxel.Game.Content;

internal static partial class Program
{
    private static void ContentTests()
    {
        const string yaml = """
            scene: '숲의 길'
            entities:
              - name: Player
                transform:
                  position: [100, 200]
                sprite:
                  texture: art/player.png
                  tint: '#102030ff'
                collider:
                  size: [32, 48]
                behavior: PlayerController
              - name: Light
                parent: Player
                visible: false
            """;
        var scene = SceneYaml.Parse(yaml);
        var text = SceneYaml.Write(scene);
        Check(scene.Name == "숲의 길" && scene.Entities[0].Collider == new Vector2(32, 48) &&
            scene.Entities[0].Tint.Rgba == 0xff302010 && !scene.Entities[1].Visible &&
            SceneYaml.Write(SceneYaml.Parse(text)) == text, "YAML round-trip preserves hierarchy, color and Unicode");
        Throws<InvalidDataException>(() => SceneYaml.Parse(yaml.Replace("art/player.png", "../player.png")), "asset path escape");
        Throws<InvalidDataException>(() => SceneYaml.Parse(yaml.Replace("32, 48", "32, NaN")), "nonfinite collider");
        Throws<InvalidDataException>(() => SceneYaml.Parse(yaml.Replace("name: Light", "name: Player")), "duplicate name");
        Throws<InvalidDataException>(() => SceneYaml.Parse(yaml.Replace("visible:", "visble:")), "unknown YAML field");
        Throws<InvalidDataException>(() => SceneYaml.Parse(yaml.Replace("visible: false", "visible: false\n    visible: true")), "duplicate YAML field");
        Throws<InvalidDataException>(() => scene.Instantiate(new Dictionary<string, Func<SceneNode, GameBehavior>>()), "unregistered C# behavior");
        List<string> events = [];
        using var runtime = scene.Instantiate(new Dictionary<string, Func<SceneNode, GameBehavior>>
        {
            ["PlayerController"] = _ => new Lifecycle(events)
        });
        runtime.Update(new(0, 120), default);
        Check(events.SequenceEqual(["+Player", "Player"]) && runtime.Find("Light")!.Parent == runtime.Find("Player"),
            "host-provided behavior and parent links");

        var editor = new SceneEditor(scene);
        var start = editor.Selected!;
        editor.Replace(start with { Name = "Day's end" });
        Check(editor.Document.Entities[1].Parent == "Day's end", "rename updates child references");
        editor.BeginGesture();
        for (int i = 0; i < 40; ++i) editor.Replace(editor.Selected! with { Transform = new(new(i, 10, 0)) });
        editor.EndGesture();
        editor.Undo();
        Check(editor.Selected!.Transform == start.Transform, "one drag is one undo step");
        editor.Redo();
        Check(editor.Selected.Transform.Position.X == 39, "redo restores final position");
        editor.Delete();
        Check(editor.Document.Entities.IsEmpty, "deleting a parent removes children");
        editor.Undo();
        editor.Duplicate();
        Check(!editor.CanRedo && editor.Document.Entities.Length == 3 && editor.Selected!.Name == "Day's end 2", "branching history");
        var keyed = editor.Selected!.SetKey(2, new(new(200, 0, 0))).SetKey(0, new(Vector3.Zero));
        editor.Replace(keyed);
        Check(keyed.Sample(1).Position.X == 100 && keyed.Sample(3).Position.X == 200, "keyframe interpolation");
        Throws<InvalidDataException>(() => editor.Replace(keyed.SetKey(5, new(Vector3.One))), "keyframe outside timeline");
        Check(editor.Selected == keyed, "invalid edits do not replace the document");
        var fullName = new string('a', 253) + "🌟x";
        var names = new SceneEditor(new SceneDocument("Long", [new(fullName, "Sprite", new Pose(Vector3.Zero))]));
        names.Duplicate();
        Check(names.Selected!.Name == new string('a', 253) + " 2", "Duplicate respects the name limit and Unicode pairs");
        var large = new Pose(Vector3.Zero, Vector3.Zero, new(1e8f));
        var transforms = new SceneEditor(new SceneDocument("Transforms",
            [new("A", "Sprite", large), new("B", "Sprite", new Pose(Vector3.One)) { Parent = "A" }]));
        transforms.Select(1);
        Throws<InvalidDataException>(() => transforms.Replace(transforms.Selected!.SetKey(0, large)),
            "Nested keyframes cannot overflow the determinant");
        Throws<InvalidDataException>(() => transforms.Replace(transforms.Selected! with
            { Transform = new Pose(new(float.MaxValue, 1, 1)) }), "Reject coordinates that overflow squared distances");
        Check(!transforms.Modified && !transforms.CanUndo, "Invalid numeric ranges preserve the entire undo stack");
        var path = Path.Combine(Path.GetTempPath(), $"duxel-scene-{Guid.NewGuid():N}.yaml");
        try
        {
            editor.Save(path);
            var loaded = SceneEditor.Open(path);
            Check(!editor.Modified && SceneYaml.Write(editor.Document) == SceneYaml.Write(loaded.Document), "atomic save and reopen");
            loaded.Select(2);
            loaded.Delete();
            loaded.Save();
            Throws<IOException>(() => editor.Save(), "external changes are preserved");
            Check(SceneEditor.Open(path).Document.Entities.Length == 2, "reload sees the last successful save");
        }
        finally { File.Delete(path); }
    }
}
