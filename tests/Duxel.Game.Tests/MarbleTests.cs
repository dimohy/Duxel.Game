using System.Numerics;
using Duxel.Game;
using Duxel.Game.Content;
using Duxel.GameStudio;

internal static partial class Program
{
    private static void MarbleTests()
    {
        var doc = SceneYaml.Parse(SceneYaml.Write(StudioScenes.New("Marble")));
        var game = new MarbleGame(doc);
        game.ValidatePlay();
        using var session = new GameSession(game);
        var tape = session.StartRecording();
        void Go(float x, float y)
        {
            Vector2 target = new(x, y);
            for (int i = 0; i < 1200 && !session.Finished; i++)
            {
                Vector2 delta = target - game.Position;
                if (delta.Length() < 2 && game.Velocity.Length() < 10) return;
                Vector2 acceleration = (delta * 3.4f - game.Velocity) / 87;
                session.Advance(1d / 120, new(acceleration / MathF.Max(1, acceleration.Length())));
            }
            if (!session.Finished) throw new InvalidOperationException($"Marble stuck at {game.Position} targeting {target}.");
        }
        Go(522, 153);
        Check(game.Stars == 1 && !game.Won, "Marble collects a star only once");
        Go(679, 172); Go(770, 185); Go(770, 329); Go(582, 330);
        Go(165, 330); Go(165, 462); Go(251, 462); Go(320, 508); Go(403, 511); Go(545, 506); Go(829, 512);
        Check(session.Finished && game.Won && !game.Lost && game.Stars == 3, "Complete all turns and open the exit");
        var result = (game.Position, game.Stars, session.Clock.Ticks);
        foreach (int hz in new[] { 30, 60, 144 })
        {
            game = new MarbleGame(doc);
            session.Load(game, tape);
            for (int i = 0; i < 120 * hz && !session.Finished; i++) session.Advance(1d / hz);
            Check(game.Won && (game.Position, game.Stars, session.Clock.Ticks) == result, $"Marble replay at {hz} Hz");
        }
        game = new MarbleGame(doc);
        session.Load(game);
        Go(351, 107);
        Check(session.Finished && game.Lost && !game.Won, "Falling into a void ends a run");
        game = new MarbleGame(doc);
        session.Load(game);
        Check(!session.Finished && !game.Lost && game.Stars == 0 && game.Position == new Vector2(118, 153),
            "Restart restores the launch position and pickups");
        game.SetCamera(new(new(10, 20, 480, 320), new(480, 320), .5f));
        for (int i = 0; i < 60; i++) session.Advance(1d / 120, new(Pointer: new(170, 76.5f), Held: GameButtons.Pointer, Inside: true));
        Check(game.Position.X > 160 && Math.Abs(game.Position.Y - 153) < .1f, "Scaled local pointer tilts the board");
        float speed = game.Velocity.Length();
        for (int i = 0; i < 30; i++) session.Advance(1d / 120, new(Held: GameButtons.Primary));
        Check(game.Velocity.Length() < speed * .1f, "Marble brake decelerates rapidly");
        using var missing = new MarbleGame(doc with { Entities = doc.Entities.RemoveAt(0) });
        Throws<InvalidDataException>(missing.ValidatePlay, "Scenes without a marble stay editable but cannot play");
        var editor = new SceneEditor(doc);
        editor.Replace(editor.Selected! with { Transform = new Pose(new(829, 512, 0)) });
        game = new MarbleGame(editor.Document);
        session.Load(game);
        session.Advance(.1);
        Check(!session.Finished && !game.Won, "Exit stays locked before collecting the stars");
    }
}
