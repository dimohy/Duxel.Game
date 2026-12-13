using System.Numerics;
using Duxel.Core;
using Duxel.Game;
using Duxel.Game.Content;
using Duxel.GameStudio;

internal static partial class Program
{
    private static void WindpostTests()
    {
        var doc = StudioScenes.New("Windpost");
        using var flight = new WindpostGame(doc);
        flight.ValidatePlay();
        int deliveries = 0;
        flight.Sound = (name, _) => { if (name == "Chime") deliveries++; };
        using var session = new GameSession(flight);
        var tape = session.StartRecording();
        while (!session.Finished && session.Clock.Ticks < 3000)
        {
            var target = flight.SpatialTransforms[flight.Next].Translation;
            var delta = target - flight.Position;
            session.Advance(1d / 60, new(new Vector2(delta.X, -delta.Y) * .53f));
        }
        Check(session.Finished && flight.Won && !flight.Lost && flight.Delivered == 8 && deliveries == 8,
            "Steer through all eight mail rings and finish once");
        var final = flight.Position;
        foreach (int rate in new[] { 30, 60, 144 })
        {
            var replay = new WindpostGame(doc);
            session.Load(replay, tape);
            for (int i = 0; i < rate * 23 && !session.Finished; i++) session.Advance(1d / rate);
            Check(session.Finished && session.Clock.Ticks == tape.Count && replay.Won && replay.Position == final &&
                replay.Delivered == 8, $"Flight recording replays identical delivery and finish at {rate} Hz");
        }
        var missed = new WindpostGame(doc);
        session.Load(missed);
        for (int i = 0; i < 1000 && !session.Finished; i++)
            session.Advance(1d / 60, new(Held: GameButtons.Primary));
        // Flying straight crosses rings 1 and 4. The fifth plane is the third miss.
        Check(missed.Lost && missed.Misses == 3 && missed.Passed == 5 && missed.Delivered == 2 &&
            missed.Speed > 15, "Boost and miss three rings to lose");
        Check(session.Advance(.1) == 0, "Finished flight does not advance");
        var courier = doc.Entities[0];
        var first = doc.Entities.First(node => node.Kind == "Ring");
        var custom = first with { Transform = new(new(3, 3.2f, -.03f), Vector3.Zero, new(2, 1, 1)) };
        var shortCourse = doc with { Entities = [courier, custom] };
        using var instant = new WindpostGame(shortCourse);
        instant.ValidatePlay();
        Check(!instant.Update(new(0, 120), default) && instant.Won, "Scaled gate crossed between fixed ticks counts once");
        Throws<InvalidDataException>(() => new WindpostGame(doc with { Entities = [courier] }).ValidatePlay(),
            "Reject an empty delivery route");
        Throws<InvalidDataException>(() => new WindpostGame(doc with { Entities = [first] }).ValidatePlay(),
            "Reject a route without a courier");
        var moved = custom with { Transform = new(new(0, 0, 4)) };
        Throws<InvalidDataException>(() => new WindpostGame(doc with { Entities = [courier, moved] }).ValidatePlay(),
            "Reject a route starting behind the courier");
        var moon = new SceneNode("Orbit", "Box", new(new(3, 4, 5), new(0, 90, 0), new(2)));
        var satellite = new SceneNode("Satellite", "Box", new(new(1, 0, 0))) { Parent = moon.Name };
        var keyed = satellite.SetKey(0, satellite.Transform).SetKey(1, new(new(3, 0, 0)));
        using var nested = new WindpostGame(doc with { Entities = [moon, keyed] });
        nested.Scrub(.5f);
        Check(Vector3.Distance(nested.SpatialTransforms[1].Translation, new(3, 4, 1)) < .0001f,
            "Nested spatial transform respects scale, yaw and interpolated translation");
        var saved = SceneYaml.Write(doc);
        Check(SceneYaml.Write(SceneYaml.Parse(saved)) == saved, "Windpost scene YAML round-trip");
    }
}
