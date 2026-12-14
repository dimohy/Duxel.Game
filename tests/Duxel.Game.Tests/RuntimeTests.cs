using System.Numerics;
using Duxel.Core;
using Duxel.Game;
using Duxel.Scenes;

internal static partial class Program
{
    private sealed class Lifecycle(List<string> log, Action<GameObject>? action = null) : GameBehavior
    {
        public override void Enter(GameObject entity) => log.Add("+" + entity.Name);
        public override void Update(GameObject entity, GameTick tick, GameInput input)
        {
            log.Add(entity.Name);
            action?.Invoke(entity);
        }
        public override void Exit(GameObject entity) => log.Add("-" + entity.Name);
    }

    private sealed class Inputs : IGameSimulation
    {
        public List<GameInput> Samples { get; } = [];
        public bool Update(GameTick time, GameInput input) { Samples.Add(input); return true; }
    }

    private static void RuntimeTests()
    {
        foreach (int hz in new[] { 30, 60, 144 })
        {
            var clock = new FixedStepClock();
            for (int i = 0; i < hz * 30; i++) clock.Advance(1d / hz, static _ => true);
            Check(clock.Ticks == 3600 && clock.DroppedTicks == 0, $"fixed steps at {hz} Hz");
        }
        var stalled = new FixedStepClock(100, 4);
        stalled.Advance(1.005, _ => true);
        Check(stalled.Ticks == 4 && stalled.DroppedTicks == 96 && Math.Abs(stalled.Interpolation - .5) < 1e-9,
            "stall drops only whole wall-time ticks");
        stalled.Paused = true;
        Check(stalled.Advance(1, _ => true) == 0 && stalled.Ticks == 4, "paused time does not accumulate");
        Throws<ArgumentOutOfRangeException>(() => stalled.Advance(double.NaN, _ => true), "reject invalid deltas");
        Throws<ArgumentOutOfRangeException>(() => new FixedStepClock(0), "reject invalid rate");

        var live = new Inputs();
        using var session = new GameSession(live);
        var tape = session.StartRecording();
        session.Advance(1d / 240, new(Pressed: GameButtons.Primary, Wheel: 1) { Relative = true, PointerDelta = new(3, 6) });
        session.Advance(5d / 240, new(Released: GameButtons.Primary, Wheel: 2) { PointerDelta = new(5, -9), DragCancelled = true });
        Check(tape[0].PointerDelta == new Vector2(8, -3) && tape[0].Relative && tape[0].DragCancelled &&
            tape[1] == default && tape[2] == default, "accumulate relative motion and cancellation exactly once");
        Check(tape.Count == 3 && tape[0].WasPressed(GameButtons.Primary) && tape[0].WasReleased(GameButtons.Primary)
            && tape[0].Wheel == 3 && tape[1] == default, "short taps survive a zero-tick frame and fire once");
        var replay = new Inputs();
        session.Load(replay, tape);
        session.Advance(.1, new(Vector2.One));
        Check(session.Finished && session.Clock.Ticks == 3 && replay.Samples.SequenceEqual(live.Samples),
            "playback consumes precisely the recorded ticks");
        Throws<ArgumentException>(() => session.Load(new Inputs(), new(60, [default(GameInput)])), "replay rate mismatch");
        Throws<InvalidOperationException>(() => tape.Record(new(1, 120), default), "recording rejects tick gaps");

        List<string> log = [];
        var scene = new GameScene("forest");
        var root = scene.Spawn("root", new(new(10, 20)), new Lifecycle(log));
        var branch = scene.Spawn("branch", new(new(2, 3)), new Lifecycle(log), root);
        Check(branch.WorldMatrix.Translation == new Vector2(12, 23), "world transform follows parent");
        scene.Spawn("switch", behavior: new Lifecycle(log, obj =>
        {
            scene.Remove(root);
            scene.Remove(obj);
            scene.Spawn("next", behavior: new Lifecycle(log));
        }));
        session.Load(scene);
        session.Advance(1d / 120);
        Check(log.SequenceEqual(["+root", "root", "+branch", "branch", "+switch", "switch", "-switch", "-branch", "-root"])
            && scene.Objects.Count == 1 && scene.Find("branch") == null, "deferred spawn and ordered teardown");
        session.Advance(1d / 120);
        session.Load(new Inputs());
        Check(log.TakeLast(3).SequenceEqual(["+next", "next", "-next"]), "scene transition releases behaviors once");
        Throws<ObjectDisposedException>(() => scene.Spawn("late"), "disposed scenes cannot spawn");

        var race = new RegattaRace();
        Throws<InvalidOperationException>(() => race.Start(RaceMode.Replay), "no replay before first race");
        race.Start(RaceMode.Training);
        race.Step(16, 1);
        Check(race.Boat.Score == 8 && !race.HasRecording, "training run is not a personal record");
        race.Start(RaceMode.Player);
        for (int i = 0; i < 160; ++i) race.Step(.1, MathF.Sin(i * .08f));
        var result = (race.Boat.Position, race.Boat.Score, race.Ticks);
        var gates = Enumerable.Range(0, 8).Select(race.Boat.PassedGate).ToArray();
        foreach (int hz in new[] { 30, 60, 144 })
        {
            race.Start(RaceMode.Replay);
            for (int i = 0; i < hz * 16; ++i) race.Step(1d / hz, -1);
            Check(result == (race.Boat.Position, race.Boat.Score, race.Ticks)
                && gates.SequenceEqual(Enumerable.Range(0, 8).Select(race.Boat.PassedGate)), $"Moonlake replay at {hz} Hz");
        }

        race.Start(RaceMode.Player);
        using var context = Context();
        using var split = Draw(context, ui => race.PlaySplit(ui, new(0, 0, 1280, 720), 1d / 60));
        Check(race.Ticks == 2 && split.TotalVertexCount > 100, "two cameras advance one simulation");
        using var next = Draw(context, ui =>
        {
            race.Boat.Draw(ui, new(0, 0, 1280, 720), RegattaView.Chart);
            race.Boat.Draw(ui, new(1400, 0, 100, 100), RegattaView.Chase);
        });
        Check(race.Ticks == 2 && next.TotalVertexCount > 0, "redrawing or hiding a camera consumes no time");
    }
}
