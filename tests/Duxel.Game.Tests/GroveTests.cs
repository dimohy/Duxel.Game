using System.Numerics;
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
        var context = Context();
        Draw(context, ui =>
        {
            if (!ui.IsPresentationPass) return;
            using var canvas = new StudioCanvas(ui);
            moved.SetCamera(new(new(0, 0, 960, 640), new(480, 320)));
            moved.Draw(canvas, true);
            Check(moved.VisibleCount > 600 && moved.Pick(new(moved.Player.X, moved.Player.Y)) == 0,
                "render populated scene and select actor in world space");
        });
    }
}
