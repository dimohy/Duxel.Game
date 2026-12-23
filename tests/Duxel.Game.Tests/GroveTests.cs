using System.Numerics;
using Duxel.Core;
using Duxel.Game;
using Duxel.Game.Content;
using Duxel.GameStudio;

internal static partial class Program
{
    private static void GroveTests()
    {
        var document = StudioScenes.New("Grove");
        var grove = (GroveGame)StudioGame.Create(SceneYaml.Parse(SceneYaml.Write(document)));
        grove.ValidatePlay();
        using (var noScout = new GroveGame(document with { Entities = document.Entities.RemoveAt(0) }))
            Throws<InvalidDataException>(noScout.ValidatePlay, "Prevent a game without its player");
        using (var noLodge = new GroveGame(document with { Entities = document.Entities.RemoveAt(1) }))
            Throws<InvalidDataException>(noLodge.ValidatePlay, "Prevent a game without the goal");
        using (var canvas = new GroveGame(StudioScenes.New("Canvas"))) canvas.ValidatePlay();
        using var session = new GameSession(grove);
        var tape = session.StartRecording();
        int sounds = 0;
        grove.Sound = (_, _) => sounds++;
        void Go(float x, float y)
        {
            var point = new Vector2(x, y);
            for (int k = 0; k < 1200 && !session.Finished; k++)
            {
                var delta = point - grove.Player;
                if (delta.Length() <= 1.3f) return;
                session.Advance(1d / 120, new(Vector2.Normalize(delta), Held: GameButtons.Primary));
            }
            if (!session.Finished) throw new InvalidOperationException($"Blocked at {grove.Player} on the way to {point}.");
        }
        Go(336, 144); Go(336, 206); Go(730, 206); Go(784, 176);
        Go(687, 200); Go(687, 496); Go(687, 450); Go(330, 450); Go(208, 496);
        Go(300, 458); Go(324, 320); Go(224, 262);
        Check(grove.Won && session.Finished && grove.Lit == 4 && sounds == 5, "walk the bridges, light four beacons and get home");
        long finish = session.Clock.Ticks;
        var replay = new GroveGame(document);
        session.Load(replay, tape);
        for (int i = 0; i < 12000 && !session.Finished; i++) session.Advance(1d / 144);
        Check(replay.Player == grove.Player && replay.Won && session.Clock.Ticks == finish, "adventure input replay");
        var editor = new SceneEditor(document);
        editor.Replace(editor.Selected! with { Transform = new Pose(new(330, 352, 0)) });
        using var moved = new GroveGame(editor.Document);
        Check(moved.Player == new Vector2(330, 352) && grove.Player != moved.Player, "editor transform drives independent play instance");
        for (int k = 0; k < 120; k++) moved.Update(new(k, 120), new(Vector2.UnitX));
        Check(moved.Player.X < 448, "river blocks a direct crossing");
        editor.Replace(editor.Selected!.SetKey(0, editor.Selected.Transform));
        using var keyed = new GroveGame(editor.Document);
        for (int k = 0; k < 60; k++) keyed.Update(new(k, 120), new(Vector2.UnitX));
        Check(keyed.Player.X > 390, "animation keys preserve player movement across ticks");
        using var context = Context();
        using var rendered = Draw(context, ui =>
        {
            if (!ui.IsPresentationPass) return;
            using var canvas = new StudioCanvas(ui);
            moved.SetCamera(new(new(0, 0, 960, 640), new(480, 320)));
            moved.Draw(canvas, true);
            Check(moved.VisibleCount > 600 && moved.Pick(new(moved.Player.X, moved.Player.Y)) == 0,
                "render populated scene and select actor in world space");
        });
        GroveParticleTests();
        GroveTerrainTests();
    }

    // A document edit replaces the preview game. Its terrain must keep the retained layers of the previous one.
    private static void GroveTerrainTests()
    {
        const int width = 1440, height = 900;
        var idle = new UiInputState(new(-20, -20), false, false, false, false, false, false, 0, 0, [], [], default, default);
        (string Key, ulong Stamp, int Commands)[] Terrain(UiContext context, StudioScreen screen)
        {
            context.NewFrame(new(1f / 60, new(width, height), new(1, 1)), idle, new(0, 0, width, height), UiTextSettings.Default);
            context.Render(screen);
            using var data = context.GetDrawData();
            return data.DrawLists.Where(x => x.StaticGeometryKey?.Contains("tile/") == true)
                .Select(x => (x.StaticGeometryKey!, x.StaticGeometryStamp, x.Commands.Count))
                .OrderBy(x => x.Item1, StringComparer.Ordinal).ToArray();
        }

        var editor = new SceneEditor(StudioScenes.New("Grove"));
        using var context = Context();
        using var screen = new StudioScreen(editor);
        for (int i = 0; i < 3; i++) Terrain(context, screen);
        var before = Terrain(context, screen);
        var game = screen.Game;
        for (int i = 0; i < 4; i++)
        {
            var pose = editor.Selected!.Transform;
            editor.Replace(editor.Selected! with { Transform = pose with { Position = pose.Position + new Vector3(8, 4, 0) } });
            Terrain(context, screen);
        }
        var after = Terrain(context, screen);
        Check(!ReferenceEquals(game, screen.Game) && before.Length > 0 &&
            before.All(x => x.Commands > 0) && before.SequenceEqual(after),
            "Moving a node keeps the retained terrain geometry");

        using var freshContext = Context();
        using var fresh = new StudioScreen(new(editor.Document));
        for (int i = 0; i < 3; i++) Terrain(freshContext, fresh);
        var rebuilt = Terrain(freshContext, fresh);
        // The stamp is a hash of the layer content. The key names the layer, so it differs in another editor.
        Check(after.Select(x => (x.Stamp, x.Commands)).SequenceEqual(rebuilt.Select(x => (x.Stamp, x.Commands))), "Retained terrain equals the terrain of a new editor");
    }

    private static void GroveParticleTests()
    {
        using var context = Context();
        var editor = new SceneEditor(StudioScenes.New("Grove"));
        editor.Replace(editor.Selected! with { Transform = new Pose(new(336, 144, 0)) });
        StudioCanvas? canvas = null;
        using var game = new GroveGame(editor.Document);
        game.SetCamera(new(new(20, 30, 800, 540), new(480, 320)));
        UiGpuParticleFrame Present(GroveGame scene)
        {
            using var data = Draw(context, ui =>
            {
                if (!ui.IsPresentationPass) return;
                canvas ??= new(ui);
                scene.Draw(canvas, true);
            });
            return data.DrawLists.SelectMany(x => x.Commands).Select(c => c.UserData).OfType<UiGpuParticleFrame>().Single();
        }
        var start = Present(game);
        game.Update(new(0, 120), default);
        var burst = Present(game);
        Check(game.Lit == 1 && start.Snapshot.Count == 72 && burst.Snapshot.Count == 96 &&
            burst.Snapshot.GetPreservedPrefixCount(start.Snapshot) == 72 && burst.DeltaSeconds > 0,
            "GPU pickup sparks preserve fireflies and published frames");
        var paused = Present(game);
        game.SetCamera(game.Camera.PanByScreenDelta(new(20, 10)));
        Check(paused.DeltaSeconds == 0 && ReferenceEquals(paused, Present(game)), "paused camera reuses the particle marker");
        for (int i = 1; i < 80; i++) game.Update(new(i, 120), default);
        var settled = Present(game);
        Check(settled.Snapshot.Count == 72 && settled.DeltaSeconds == .05f &&
            settled.Snapshot.GetPreservedPrefixCount(burst.Snapshot) == 72, "GPU sparks expire without respawning ambient particles");
        game.Dispose();
        using var retry = new GroveGame(editor.Document);
        retry.SetCamera(game.Camera);
        var reset = Present(retry);
        Check(start.System.IsDisposed && !reset.System.IsDisposed && reset.Snapshot.GetPreservedPrefixCount(start.Snapshot) == 0 &&
            reset.Snapshot.Initial.Span[0].Position == start.Snapshot.Initial.Span[0].Position,
            "GPU restart releases the old field and restores deterministic seeds");
        canvas!.Dispose();
    }
}
