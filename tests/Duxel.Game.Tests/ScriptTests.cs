using Duxel.App;
using Duxel.Game;
using Duxel.Game.Content;
using Duxel.GameStudio;
using Duxel.Core;

internal static partial class Program
{
    private sealed class ClockGame : GameScript
    {
        public override void Draw(UiImmediateContext ui, UiRect viewport) { }
    }

    [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Method, Name = "WindowOptions")]
    private static extern DuxelAppOptions WindowOptions(GameScript game, UiScreen screen, string title, int width, int height);

    private static void LiveClockTests()
    {
        var hook = typeof(DuxelFrameOptions).GetProperty("SurfaceUnavailable")
            ?? throw new NotSupportedException("This test requires a Duxel runtime with SurfaceUnavailable.");
        using var game = new ClockGame();
        using var session = game.Open(new SceneDocument("Clock", []), new Dictionary<string, Func<SceneNode, GameBehavior>>(), ".");
        var clock = session.Clock;
        var screen = game.CreateScreen(session, () => { }, () => { });
        var options = WindowOptions(game, screen, game.WindowTitle, 1280, 720);
        var context = Context();
        var input = new UiInputState(new(400, 300), false, false, false, false, false, false, 0, 0, [], [], default, default);
        void Frame(float dt)
        {
            context.NewFrame(new(dt, new(1280, 720), new(1, 1)), input, new(0, 0, 1280, 720), UiTextSettings.Default);
            context.Render(options.Screen);
            using var data = context.GetDrawData();
        }
        Frame(.125f);
        Frame(.125f);
        Check(clock.Ticks == 7 && clock.Interpolation == .5, "Live screen retains a partial tick");
        var suspend = hook.GetValue(options.Frame) as Action;
        suspend?.Invoke();
        suspend?.Invoke();
        Frame(3f);
        Check(clock.Ticks == 7 && clock.Interpolation == .5 && clock.DroppedTicks == 0,
            "Resume without replaying the hidden interval or losing a partial tick");
        Frame(.125f);
        Check(clock.Ticks == 15, "Resume normal fixed steps after restoring the surface");
        Frame(3f);
        Check(clock.Ticks == 30, "A slow visible frame still advances up to a quarter second");
    }

    private sealed class Walker : GameBehavior
    {
        public override void Update(GameObject entity, GameTick tick, GameInput input) =>
            entity.Transform = new(entity.Transform.Position + input.Move);
    }

    private sealed class ProbeGame : GameScript
    {
        private int _presses;
        private float _wheel;
        public int Stops;
        public override void Draw(UiImmediateContext ui, UiRect viewport) => throw new InvalidOperationException();
        public override bool Update(GameTick tick, GameInput input)
        {
            if (input.WasPressed(GameButtons.Primary)) _presses++;
            _wheel += input.Wheel;
            return true;
        }
        public override void Stop() => Stops++;
        public override void Observe(IDictionary<string, double> state)
        {
            state["x"] = Scene.Find("Hero")!.Transform.Position.X;
            state["presses"] = _presses;
            state["wheel"] = _wheel;
        }
    }

    private static void ScriptTests()
    {
        foreach (string name in StudioScenes.Templates)
        {
            var doc = StudioScenes.New(name) with
            {
                Effects = new() { SunAngle = -30, Post = new(.2f, -.1f, .2f, .1f), Particles = false }
            };
            var encoded = CompiledScene.Encode(doc);
            var copy = CompiledScene.Decode(encoded);
            Check(SceneYaml.Write(doc) == SceneYaml.Write(copy) &&
                SceneYaml.Write(copy) == SceneYaml.Write(CompiledScene.Decode(new MemoryStream(encoded))),
                $"Compiled scene bytes and stream retain {name} data and effects");
        }
        var scene = new SceneDocument("Demo", [
            new("Hero", "Agent", new(new(10, 9, 8))) { Behavior = "Walker", Keys = [new(0, new(new(3, 2, 1)))] },
            new("Lamp", "Light", new(new(4, 5, 6))) { Parent = "Hero", Tint = new(0xabcdefffu) }]);
        var loaded = CompiledScene.Decode(CompiledScene.Encode(scene));
        const string label = "한글 日本語 \"quoted\" \\ 🏝";
        Check(CompiledScene.Decode(CompiledScene.Encode(scene with { Name = label })).Name == label,
            "Compiled scene preserves Unicode and escape characters");
        Throws<InvalidDataException>(() => CompiledScene.Decode("null"u8), "Reject missing compiled scenes");
        Throws<System.Text.Json.JsonException>(() => CompiledScene.Decode("{"u8), "Reject truncated compiled scenes");
        Check(SceneYaml.Write(scene) == SceneYaml.Write(loaded), "Named script, parent, key and color survive baking");
        var bindings = new Dictionary<string, Func<SceneNode, GameBehavior>> { ["Walker"] = _ => new Walker() };
        using var game = new ProbeGame();
        using var session = game.Open(loaded, bindings, ".");
        GameStep[] scenario = [new(3, "Right, Primary", Wheel: 2, Expect: new() { ["x"] = 13 }),
            new(1), new(2, "Left, Primary", Expect: new() { ["presses"] = 2, ["x"] = 11, ["wheel"] = 2 })];
        var result = GamePlayTest.Run(session, scenario);
        Check(result.Passed && result.Observations[^1].Tick == 6, "Fixed input, entity script and root state run without drawing");
        Throws<ArgumentException>(() => GamePlayTest.Run(session, scenario), "Avoid reusing state between tests");
        using var split = new ProbeGame().Open(loaded, bindings, ".");
        Check(GamePlayTest.Inspect(split).Tick == 0, "Inspect without advancing the simulation");
        GamePlayTest.Advance(split, [scenario[0] with { Ticks = 1, Expect = null }]);
        var tail = GamePlayTest.Advance(split, [scenario[0] with { Ticks = 2, Wheel = 0 }, .. scenario[1..]]);
        Check(tail.Passed && tail.Observations.Zip(result.Observations).All(pair =>
            pair.First.Tick == pair.Second.Tick && pair.First.State.SequenceEqual(pair.Second.State)),
            "Step across requests without repeating wheel, button edges or resetting objects");
        Throws<ArgumentException>(() => GamePlayTest.Advance(split, [new(), new(0)]), "Reject the entire invalid batch");
        Check(GamePlayTest.Inspect(split).Tick == 6, "An invalid batch advances no time");
        split.Clock.Paused = true;
        Throws<ArgumentException>(() => GamePlayTest.Advance(split, [new()]), "Reject a stopped clock");
        session.Dispose();
        game.Dispose();
        Check(game.Stops == 1, "Stop each script once");
        using var again = new ProbeGame().Open(loaded, bindings, ".");
        var wrong = GamePlayTest.Run(again, [new(1, Expect: new() { ["missing"] = 0, ["x"] = 11 })]);
        Check(!wrong.Passed && wrong.Mismatches[0].Actual == null && wrong.Mismatches[1].Actual == 10,
            "Distinguish missing observations from zero and report actual values");
        Throws<ArgumentException>(() => GamePlayTest.Validate([new(1, "invalid")]), "Reject misspelled controls");
        Throws<ArgumentException>(() => GamePlayTest.Validate([new(1, X: 42)]), "Reject incomplete pointer");
        Throws<ArgumentException>(() => GamePlayTest.Validate([new(GamePlayTest.MaxTicks), new()]), "Bound test duration");
    }
}
