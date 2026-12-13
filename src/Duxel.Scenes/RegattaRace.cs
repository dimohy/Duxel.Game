using Duxel.Core;
using Duxel.Game;

namespace Duxel.Scenes;

public enum RaceMode { Player, Training, Replay }

/// <summary>One race, one input stream, any number of cameras. The host owns the pause policy.</summary>
public sealed class RegattaRace
{
    private const int Rate = 120;
    // The eight-gate course ends within 15 seconds. Allow a whole race in one call
    // for training and replay, even when a host is advancing without a display.
    private readonly FixedStepClock _clock = new(Rate, 16 * Rate);
    private readonly Func<GameTick, bool> _advance;
    private InputTape<float> _run = new(Rate);
    private InputTape<float> _recording = new(Rate);
    private float _target;

    public MoonlakeRegatta Boat { get; } = new();
    public RaceMode Mode { get; private set; }
    public int? Best { get; private set; }
    public bool HasRecording => _recording.Count > 0;
    public long Ticks => _clock.Ticks;

    public RegattaRace() => _advance = Advance;

    public void Start(RaceMode mode)
    {
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        if (mode == RaceMode.Replay && !HasRecording)
            throw new InvalidOperationException("Finish a race before replaying it.");
        Boat.Restart();
        _run.Clear();
        _clock.Reset();
        Mode = mode;
    }

    public void Step(double elapsedSeconds, float target)
    {
        if (Boat.Finished) return;
        if (!float.IsFinite(target)) throw new ArgumentOutOfRangeException(nameof(target));
        _target = Math.Clamp(target, -1, 1);
        _clock.Advance(elapsedSeconds, _advance);
    }

    private bool Advance(GameTick tick)
    {
        var input = Mode switch
        {
            RaceMode.Training => Boat.NextGateCenter,
            RaceMode.Replay => _recording.Read(tick),
            _ => _target
        };
        if (Mode == RaceMode.Player) _run.Record(tick, input);
        Boat.Advance(tick.DeltaSeconds, input);
        if (Boat.Finished && Mode == RaceMode.Player)
        {
            Best = Math.Max(Best ?? 0, Boat.Score);
            // Preserve the last completed recording when a new race is abandoned.
            (_recording, _run) = (_run, _recording);
        }
        return !Boat.Finished;
    }

    private float Steering(UiImmediateContext ui, UiRect area, GameInput input) =>
        input.Move.X != 0 ? input.Move.X : Boat.ReadSteering(ui, area);

    public bool Play(UiImmediateContext ui, UiRect area, double seconds, RegattaView view, GameInput input = default)
    {
        if (!ui.IsPresentationPass) return false;
        Step(seconds, Steering(ui, area, input));
        return Boat.Draw(ui, area, view);
    }

    public bool PlaySplit(UiImmediateContext ui, UiRect area, double seconds, GameInput input = default)
    {
        if (!ui.IsPresentationPass) return false;
        var width = area.Width * .5f;
        var left = new UiRect(area.X, area.Y, width, area.Height);
        var right = new UiRect(area.X + width, area.Y, width, area.Height);
        Step(seconds, Steering(ui, ui.GetMousePos().X < right.X ? left : right, input));
        var chart = Boat.Draw(ui, left, RegattaView.Chart);
        var chase = Boat.Draw(ui, right, RegattaView.Chase);
        return chart || chase;
    }
}
