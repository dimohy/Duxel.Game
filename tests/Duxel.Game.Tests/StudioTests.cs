using System.Numerics;
using Duxel.Core;
using Duxel.Game;
using Duxel.Game.Content;
using Duxel.GameStudio;

internal static partial class Program
{
    private static void StudioTests(string output)
    {
        Directory.CreateDirectory(output);
        const int width = 1440, height = 900;
        var context = Context();
        int closed = 0;
        using var screen = new StudioScreen(workspace: output) { ClosePlayer = () => closed++ };
        var idle = new UiInputState(new(-20, -20), false, false, false, false, false, false, 0, 0, [], [], default, default);
        UiMeshView? meshView = null;
        UiGpuParticleFrame? lights = null;
        void Frame(UiInputState? input = null)
        {
            context.NewFrame(new(1f / 60, new(width, height), new(1, 1)), input ?? idle, new(0, 0, width, height), UiTextSettings.Default);
            context.Render(screen);
            using var data = context.GetDrawData();
            meshView = null;
            lights = null;
            foreach (var list in data.DrawLists.AsSpan())
                foreach (ref readonly var command in list.Commands.AsSpan())
                {
                    if (command.UserData is UiMeshBatch mesh) meshView = mesh.View;
                    if (command.UserData is UiGpuParticleFrame particles) lights = particles;
                }
            if (screen.Error != null) throw new InvalidOperationException(screen.Error);
        }
        void Click(float x, float y)
        {
            var state = idle with { MousePosition = new(x, y) };
            Frame(state with { LeftMousePressed = true, LeftMouseDown = true });
            Frame(state with { LeftMouseReleased = true });
        }

        void Key(UiKey key, KeyModifiers modifiers = KeyModifiers.None)
        {
            Frame(idle with { KeyEvents = [new(key, true, modifiers)], Modifiers = modifiers });
            Frame(idle with { KeyEvents = [new(key, false, modifiers)] });
        }

        for (int i = 0; i < 8; i++) Frame();
        void Batch(UiScreen target, params UiInputState[] inputs)
        {
            context.NewInputBatch(new(1f / 60, new(width, height), new(1, 1)), inputs,
                new(0, 0, width, height), UiTextSettings.Default);
            context.Render(target);
            using var data = context.GetDrawData();
        }

        var run = idle with { MousePosition = new(675, 28) };
        Frame(run with { LeftMousePressed = true, LeftMouseDown = true });
        Check(!screen.Playing, "Pressing Play alone does not start a session");
        Frame(idle with { LeftMouseReleased = true });
        Check(!screen.Playing, "Releasing outside Play cancels the click");
        Frame(idle with { LeftMousePressed = true, LeftMouseDown = true });
        Frame(run with { LeftMouseReleased = true });
        Check(!screen.Playing, "Releasing over Play after pressing elsewhere does nothing");
        Click(740, 27);
        Click(780, 27);
        Check(!screen.Playing && !screen.Paused, "Disabled Pause and Stop do not change edit mode");
        Key(UiKey.Tab);
        Key(UiKey.Enter);
        Check(screen.Playing, "Tab reaches Play and Enter starts a session");
        var running = screen.Game;
        Key(UiKey.Space);
        Key(UiKey.Enter);
        Check(screen.Playing && ReferenceEquals(screen.Game, running), "Play mode keeps Space and Enter for the game");
        Click(740, 27);
        Check(screen.Paused, "The pause button remains available during play");
        Click(780, 27);
        Check(!screen.Playing, "Stop returns to the editor");
        Frame();
        Key(UiKey.Tab);
        Frame(idle with { KeyEvents = [new(UiKey.Space, true, default)] });
        Check(!screen.Playing, "Keyboard button waits for Space release");
        Frame(idle with { KeyEvents = [new(UiKey.Space, false, default)] });
        Check(screen.Playing, "Space release activates the focused button once");
        screen.Stop();
        Frame();
        var console = idle with { MousePosition = new(1254, 680) };
        Batch(screen, console with { LeftMouseDown = true, LeftMousePressed = true },
            console with { LeftMouseReleased = true });
        Check(screen.ShowConsole, "Fast Console press and release activates only that tab");
        Key(UiKey.Tab, KeyModifiers.Shift);
        Key(UiKey.Space);
        Check(!screen.ShowConsole, "Shift+Tab and Space return to the Profiler tab");
        Click(1411, 680);
        Check(screen.ExpandedProfile, "Expand diagnostics from the Profiler toolbar");
        Click(1411, 76);
        Check(!screen.ExpandedProfile, "Restore the inspector from expanded diagnostics");
        Key(UiKey.F2);
        Click(675, 28);
        Check(!screen.Playing, "A modal prompt blocks the editor toolbar");
        Key(UiKey.Escape);
        Frame();

        var map = new GameInputMap();
        GameInput result = default;
        int passes = 0;
        var reader = new Screen(ui =>
        {
            var sample = map.Read(ui, new(10, 20, 400, 400));
            if (ui.IsPresentationPass) { result = sample; passes++; }
        });
        Batch(reader, idle with { KeyEvents = [new(UiKey.E, true, default)] },
            idle with { KeyEvents = [new(UiKey.E, false, default)] });
        Check(passes == 1 && result.WasPressed(GameButtons.Next) && result.WasReleased(GameButtons.Next)
            && !result.IsDown(GameButtons.Next), "Keep both edges of a key tap across ordered input passes");
        Batch(reader, idle);
        Check(result == new GameInput(Pointer: new(-30, -40)), "Consume a batched tap only once");
        Batch(reader, idle with { MousePosition = new(90, 120), LeftMouseDown = true, LeftMousePressed = true },
            idle with { MousePosition = new(-20, -20), LeftMouseReleased = true });
        Check(result.WasPressed(GameButtons.Pointer) && result.WasReleased(GameButtons.Pointer)
            && result.Inside && result.Pointer == new Vector2(80, 100), "Retain pointer press position when released outside");
        Batch(screen, idle with { KeyEvents = [new(UiKey.F5, true, default)] },
            idle with { KeyEvents = [new(UiKey.F5, false, default)] });
        Check(screen.Playing, "Studio sees F5 in a down/up batch");
        screen.Stop();
        Batch(screen, idle with { MousePosition = new(100, 140), LeftMouseDown = true, LeftMousePressed = true },
            idle with { MousePosition = new(100, 140), LeftMouseReleased = true });
        Check(screen.Editor.Selection == 1, "Studio handles a fast click in the hierarchy");
        screen.Editor.Select(0);
        Frame();
        var editor = screen.Editor;
        var original = editor.Selected!.Transform.Position;
        var start = screen.Camera.WorldToScreen(new(original.X, original.Y));
        var stop = screen.Camera.WorldToScreen(new(original.X - 32, original.Y + 24));
        Frame(idle with { MousePosition = start, LeftMouseDown = true, LeftMousePressed = true });
        Frame(idle with { MousePosition = stop, LeftMouseDown = true });
        Frame(idle with { MousePosition = stop, LeftMouseReleased = true });
        Check(Vector3.Distance(editor.Selected!.Transform.Position, original + new Vector3(-32, 24, 0)) < .01f, "viewport drag");
        Key(UiKey.Z, KeyModifiers.Ctrl);
        Check(editor.Selected!.Transform.Position == original && !editor.CanUndo, "one gesture, one undo");
        Key(UiKey.Y, KeyModifiers.Ctrl);
        Key(UiKey.K);
        Check(editor.Selected!.Keys.Length == 1, "timeline add key");
        Click(width * .5f - 45, 28);
        Frame();
        Check(screen.Playing && screen.Ticks > 0, "play button");
        var copy = SceneYaml.Write(editor.Document);
        Frame(idle with { KeyEvents = [new(UiKey.D, true, default)] });
        for (int i = 0; i < 20; i++) Frame();
        Frame(idle with { KeyEvents = [new(UiKey.D, false, default)] });
        Frame();
        Check(((GroveGame)screen.Game!).Player.X > original.X, "live keyboard input");
        Key(UiKey.P);
        long paused = screen.Ticks;
        Frame(); Frame();
        Check(screen.Paused && screen.Ticks == paused, "pause");
        Key(UiKey.Escape);
        Check(!screen.Playing && SceneYaml.Write(editor.Document) == copy, "stop restores authoring data");
        Key(UiKey.S, KeyModifiers.Ctrl);
        Frame();
        Key(UiKey.Enter);
        Check(editor.FilePath != null && SceneYaml.Write(SceneEditor.Open(editor.FilePath).Document) == copy, "save dialog and reload");
        Key(UiKey.O, KeyModifiers.Ctrl);
        Key(UiKey.Enter);
        Check(!ReferenceEquals(screen.Editor, editor) && SceneYaml.Write(screen.Editor.Document) == copy, "open the saved file in Studio");
        editor = screen.Editor;
        Click(105, 142);
        Check(editor.Selected!.Kind == "Cabin", "hierarchy selects a cabin");
        var position = editor.Selected.Transform.Position;
        Frame(idle with { MousePosition = new(1242, 196), LeftMouseDown = true, LeftMousePressed = true });
        Frame(idle with { MousePosition = new(1258, 196), LeftMouseDown = true });
        Frame(idle with { MousePosition = new(1258, 196), LeftMouseReleased = true });
        Check(editor.Selected.Transform.Position.X == position.X + 16, "edit numeric inspector by dragging");
        var count = editor.Document.Entities.Length;
        Click(102, 727);
        Check(editor.Document.Entities.Length == count + 1 && editor.Selected!.Kind == "Pine", "add scene object from the asset palette");
        Key(UiKey.K);
        Click(692, 808);
        Key(UiKey.RightArrow);
        Check(editor.Selected.Keys.Length == 2 && screen.Time > 1 && screen.Time < 3, "scrub, nudge and create another key");
        Click(1260, 727);
        Frame();
        Check(screen.PresentedFrames > 30, "editor continues presenting");
        Check(!screen.CanClose(), "Unsaved scene blocks a native window close request");
        Frame();
        Key(UiKey.Enter);
        Check(closed == 0 && editor.Modified && !screen.CanClose(), "Keep editing is the safe default");
        Frame();
        Key(UiKey.DownArrow);
        Key(UiKey.Enter);
        var saved = SceneYaml.Write(editor.Document);
        Check(closed == 1 && !editor.Modified && screen.CanClose() &&
            SceneYaml.Write(SceneEditor.Open(editor.FilePath!).Document) == saved, "Save changes before closing");
        Key(UiKey.D, KeyModifiers.Ctrl);
        Check(!screen.CanClose(), "A new edit requires a new decision");
        Frame();
        Key(UiKey.DownArrow);
        Key(UiKey.DownArrow);
        Key(UiKey.Enter);
        Check(closed == 2 && SceneYaml.Write(SceneEditor.Open(editor.FilePath!).Document) == saved,
            "Discard and close leaves the on-disk document intact");
        File.Delete(editor.FilePath!);
        screen.Open(new(StudioScenes.New("Windpost")));
        Frame();
        var flight = (WindpostGame)screen.Game!;
        var cam = flight.EditorView;
        Check(cam.Project(flight.Position, out var origin) && flight.Pick(origin) == 0, "Pick the courier through a 3D camera");
        var pointer = idle with { MousePosition = new(origin.X, origin.Y - 32) };
        var higher = pointer with { MousePosition = new(origin.X, origin.Y - 58) };
        Frame(pointer with { LeftMousePressed = true, LeftMouseDown = true });
        Frame(higher with { LeftMouseDown = true });
        Frame(higher with { LeftMouseReleased = true });
        var moved = screen.Editor.Selected!.Transform.Position;
        Check(moved.Y > 3.5f && moved.X == 0 && moved.Z == 0, "3D Y handle drags along the selected axis");
        Key(UiKey.Z, KeyModifiers.Ctrl);
        Check(screen.Editor.Selected!.Transform.Position == flight.Position, "Undo a 3D gesture in one step");
        Frame(pointer with { RightMouseDown = true, RightMousePressed = true });
        Frame(higher with { RightMouseDown = true });
        Frame(higher with { RightMouseReleased = true });
        var rotated = ((WindpostGame)screen.Game!).EditorView;
        Check(Vector3.Distance(rotated.Eye, cam.Eye) > 1, "Orbit the 3D scene");
        Key(UiKey.F);
        Frame();
        Check(((WindpostGame)screen.Game!).EditorView.Project(flight.Position, out var focus) &&
            Math.Abs(focus.X - screen.Viewport.X - screen.Viewport.Width / 2) < .1f, "Frame selected 3D object");
        Key(UiKey.D, KeyModifiers.Ctrl);
        Check(screen.Editor.Selected!.Transform.Position == flight.Position + new Vector3(1, 0, -1),
            "Duplicate 3D objects in world units");
        var modelFile = Path.Combine(output, "courier.gltf");
        using (var sourceModel = WindpostAssets.OpenCourier())
        using (var destination = File.Create(modelFile)) sourceModel.CopyTo(destination);
        var world = StudioScenes.New("Windpost");
        screen.Open(new(world with { Entities = world.Entities.SetItem(0, world.Entities[0] with { Model = "courier.gltf" }) }));
        Frame();
        screen.Play();
        Frame();
        Check(screen.Game is WindpostGame { BatchedDraws: > 0, Triangles: > 1000, Culled: > 0 },
            "Imported model participates in a live 3D scene");
        screen.Stop();
        File.Delete(modelFile);

        var missing = new SceneEditor(world with
        {
            Entities = world.Entities.SetItem(0, world.Entities[0] with { Model = "courier.gltf" })
        });
        screen.Open(missing);
        Batch(screen, idle, idle);
        Check(screen.Error != null && screen.Game == null, "Report a missing model in the editor");
        Batch(screen, idle with { KeyEvents = [new(UiKey.F5, true, default)] },
            idle with { KeyEvents = [new(UiKey.F5, false, default)] });
        Check(screen.Error != null && !screen.Playing, "A scene with unavailable models never enters play");
        missing.Replace(world.Entities[0]);
        Frame();
        Check(screen.Error == null && screen.Game != null, "Correcting the broken reference restores the preview");

        var tree = new SceneEditor(new SceneDocument("Nested", [
            new("Parent", "Pine", new(Vector3.Zero)),
            new("Sibling", "Maple", new(Vector3.One)),
            new("Branch", "Pine", new(Vector3.One)) { Parent = "Parent" },
            new("Leaf", "Flower", new(Vector3.One)) { Parent = "Branch" }
        ]));
        screen.Open(tree);
        Frame();
        Click(96, 139);
        Check(tree.Selection == 2, "Children are grouped without reordering the document");
        Click(96, 168);
        Check(tree.Selection == 3, "Expand through two levels");
        Click(32, 139);
        Click(96, 168);
        Check(tree.Selection == 1, "Nested expander hides grandchildren only");
        Click(32, 139);
        Click(18, 110);
        Click(96, 139);
        Check(tree.Selection == 1, "Collapsing a parent hides the whole subtree");
        screen.Open(new(StudioScenes.New("Windpost")));
        Frame();
        var preview = screen.Game;
        Click(1260, 77);
        Check(screen.ShowEffects && meshView is { ShadowMap.Enabled: true, PostEffects.Enabled: true },
            "Select the effects tab and inspect the active mesh view");
        var initialSun = meshView!.Value.ToLight;
        Frame(idle with { MousePosition = new(1312, 180), LeftMousePressed = true, LeftMouseDown = true });
        Frame(idle with { MousePosition = new(1345, 180), LeftMouseDown = true });
        Frame(idle with { MousePosition = new(1358, 180), LeftMouseReleased = true });
        Check(screen.Editor.Document.Effects.SunAngle > 140 && meshView?.ToLight != initialSun &&
            ReferenceEquals(screen.Game, preview), "Lighting slider updates the active scene without rebuilding it");
        Key(UiKey.Z, KeyModifiers.Ctrl);
        Check(meshView?.ToLight == initialSun && !screen.Editor.CanUndo, "Undo the complete light drag");
        Key(UiKey.Y, KeyModifiers.Ctrl);
        Check(meshView?.ToLight != initialSun, "Redo the light drag");
        Click(1295, 385);
        Check(meshView?.ShadowMap.Resolution == 512, "Switch the shadow map size");
        Click(1404, 319);
        Click(1404, 421);
        Check(meshView is { ShadowMap.Enabled: false, PostEffects.Enabled: false }, "Disable both offscreen effects");
        string effectsFile = Path.Combine(output, "effects.yaml");
        screen.Editor.Save(effectsFile);
        screen.Open(SceneEditor.Open(effectsFile));
        Frame();
        Check(meshView is { ShadowMap.Enabled: false, PostEffects.Enabled: false } && screen.Editor.Document.Effects.ShadowResolution == 512,
            "Reload a scene file and render its saved effects");
        File.Delete(effectsFile);
        Click(1260, 77);
        Click(1399, 111);
        Check(screen.Editor.Document.Effects == SceneEffects.Default && meshView is { ShadowMap.Enabled: true, PostEffects.Enabled: true },
            "Restore default scene effects");
        screen.Play();
        Frame();
        var player = screen.Game;
        Click(1404, 319);
        Check(ReferenceEquals(player, screen.Game) && screen.Ticks > 0 && meshView is { ShadowMap.Enabled: false } &&
            screen.Editor.Document.Effects.Shadows, "Play preview changes stay isolated without restarting the game");
        Key(UiKey.Z, KeyModifiers.Ctrl);
        Check(meshView is { ShadowMap.Enabled: true }, "Play preview has separate undo");
        Click(1404, 421);
        Click(1399, 111);
        Click(1404, 319);
        screen.Stop();
        Frame();
        Check(meshView is { ShadowMap.Enabled: true, PostEffects.Enabled: false }, "Only explicitly applied play effects survive Stop");
        Click(1407, 679);
        Check(screen.ExpandedProfile, "Expand the profiler");
        Click(1407, 76);
        Check(!screen.ExpandedProfile, "Return from the expanded profiler");
        screen.Open(new(StudioScenes.New("Grove")));
        Frame();
        var before = lights!.Snapshot;
        Click(1260, 77);
        Click(1300, 282);
        Check(lights?.Snapshot.Count > 250 && lights.Snapshot.GetPreservedPrefixCount(before) == before.Count,
            "Adding fireflies preserves the existing GPU particle prefix");
        var changed = lights!.Snapshot;
        Click(1340, 316);
        Click(1250, 350);
        Check(lights!.Radius > 4 && lights.Speed < 12 && ReferenceEquals(lights.Snapshot, changed),
            "Particle speed and radius retain live simulation state");
        Click(1404, 251);
        Check(lights == null && !screen.Editor.Document.Effects.Particles, "Turn off particle simulation");
        Key(UiKey.Z, KeyModifiers.Ctrl);
        Check(lights != null && lights.Snapshot.Count == changed.Count, "Undo restores the chosen particle count");
        foreach (var key in StudioScenes.Templates)
        {
            screen.Open(new(StudioScenes.New(key)));
            Frame();
            screen.Play();
            for (int i = 0; i < 8; i++) Frame();
            Frame();
            screen.Stop();
        }
    }
}
