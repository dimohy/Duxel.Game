using System.Numerics;
using System.Text.Json.Serialization;

namespace Duxel.Game;

/// <summary>Hold actions for Ticks fixed updates. An empty step releases the previous buttons.
/// Wheel is delivered on the first tick only. X and Y are local window coordinates.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GameStep(int Ticks = 1, string? Buttons = null, float? X = null, float? Y = null,
    float Wheel = 0, Dictionary<string, double>? Expect = null, string? Command = null);

public sealed record GameObservation(long Tick, bool Finished, Dictionary<string, double> State);
public sealed record GameMismatch(int Step, string Key, double Expected, double? Actual);
public sealed record GamePlayResult(GameObservation[] Observations, GameMismatch[] Mismatches)
{
    public bool Passed => Mismatches.Length == 0;
}

/// <summary>Plays the same inputs through the live input map and clock on a fresh game.
/// Only the script's Observe hook runs between steps. No time or input is taken from the desktop.</summary>
public static class GamePlayTest
{
    public const int MaxSteps = 256, MaxTicks = 36000;

    public static void Validate(IReadOnlyList<GameStep> steps)
    {
        ArgumentNullException.ThrowIfNull(steps);
        if (steps.Count is < 1 or > MaxSteps) throw new ArgumentException($"Supply 1 to {MaxSteps} steps.");
        int total = 0;
        foreach (var step in steps)
        {
            if (step == null || step.Ticks < 1 || step.Ticks > MaxTicks - total)
                throw new ArgumentException($"Each step needs at least one tick and the total cannot exceed {MaxTicks}.");
            total += step.Ticks;
            if (step.Command is { } command && (string.IsNullOrWhiteSpace(command) || command.Length > 4096))
                throw new ArgumentException("Supply a game command of 1..4096 characters or omit it.");
            if (step.X.HasValue != step.Y.HasValue || !float.IsFinite(step.X ?? 0) ||
                !float.IsFinite(step.Y ?? 0) || !float.IsFinite(step.Wheel))
                throw new ArgumentException("Provide both pointer coordinates or neither. Use finite numbers.");
            if (step.Expect?.Any(p => string.IsNullOrWhiteSpace(p.Key) || !double.IsFinite(p.Value)) == true)
                throw new ArgumentException("Use named, finite expectations.");
            ParseButtons(step.Buttons);
        }
    }

    /// <summary>Parse the comma-separated logical actions used by a test or a live player.</summary>
    public static GameButtons ParseButtons(string? names)
    {
        GameButtons actions = 0;
        if (string.IsNullOrWhiteSpace(names)) return actions;
        foreach (var name in names.Split(',', StringSplitOptions.TrimEntries))
        {
            if (name.Length == 0 || !char.IsAsciiLetter(name[0]) ||
                !Enum.TryParse<GameButtons>(name, true, out var button) || !Enum.IsDefined(button))
                throw new ArgumentException($"Unknown button '{name}'. Use {string.Join(", ", Enum.GetNames<GameButtons>())}.");
            actions |= button;
        }
        return actions;
    }

    public static GamePlayResult Run(GameSession session, IReadOnlyList<GameStep> steps)
    {
        Validate(steps);
        if (session.Clock.Ticks != 0 || session.Clock.Paused || session.Simulation is not GameScript game)
            throw new ArgumentException("Start a fresh, unpaused script session before playing test inputs.", nameof(session));
        return Continue(session, steps, game);
    }

    /// <summary>Continue a script without resetting buttons, the clock, or the scene. Steps are numbered per batch.</summary>
    public static GamePlayResult Advance(GameSession session, IReadOnlyList<GameStep> steps)
    {
        Validate(steps);
        if (session.Clock.Paused || session.Simulation is not GameScript game)
            throw new ArgumentException("Use an unpaused script session.", nameof(session));
        return Continue(session, steps, game);
    }

    /// <summary>Read the same observable state as a test checkpoint, without taking a tick.</summary>
    public static GameObservation Inspect(GameSession session)
    {
        if (session.Simulation is not GameScript game)
            throw new ArgumentException("Use a script session.", nameof(session));
        var values = new Dictionary<string, double>(StringComparer.Ordinal);
        game.Observe(values);
        if (values.Any(p => string.IsNullOrWhiteSpace(p.Key) || !double.IsFinite(p.Value)))
            throw new InvalidDataException("Observe must report named, finite numbers.");
        return new(session.Clock.Ticks, session.Finished, values);
    }

    private static GamePlayResult Continue(GameSession session, IReadOnlyList<GameStep> steps, GameScript game)
    {
        var observations = new List<GameObservation>(steps.Count);
        var failures = new List<GameMismatch>();
        for (int i = 0; i < steps.Count; i++)
        {
            var step = steps[i];
            GameButtons actions = ParseButtons(step.Buttons);
            if (step.Command is { } command)
            {
                if (session.Finished) throw new InvalidOperationException("Cannot send a command after the game ends.");
                game.Command(command);
            }
            var pointer = new Vector2(step.X ?? 0, step.Y ?? 0);
            for (int j = 0; j < step.Ticks; j++)
            {
                if (session.Finished)
                    throw new InvalidOperationException($"Game finished at tick {session.Clock.Ticks} before step {i + 1} completed.");
                var input = game.Input.Sample(actions) with
                {
                    Pointer = pointer, Inside = step.X.HasValue && pointer.X >= 0 && pointer.Y >= 0 &&
                        pointer.X < game.Viewport.Width && pointer.Y < game.Viewport.Height,
                    Wheel = j == 0 ? step.Wheel : 0
                };
                session.Advance(1d / session.Clock.Rate, input);
            }
            var observation = Inspect(session);
            observations.Add(observation);
            var values = observation.State;
            if (step.Expect == null) continue;
            foreach (var (key, expected) in step.Expect)
            {
                if (!values.TryGetValue(key, out double actual)) failures.Add(new(i + 1, key, expected, null));
                else if (Math.Abs(actual - expected) > 1e-6) failures.Add(new(i + 1, key, expected, actual));
            }
        }
        return new(observations.ToArray(), failures.ToArray());
    }
}
