using System.Numerics;
using Duxel.Core;
using Duxel.Game;

internal static partial class Program
{
    private static void MotionHistoryTests()
    {
        var history = new GameMotionHistory(100);
        var tape = new InputTape<int>(100);
        for (int i = 0; i < 100; i++) tape.Record(new(i, 100), i < 70 ? i : 70);

        foreach (int latency in new[] { 0, 3, 8 })
        {
            history.Reset();
            var remote = new RemoteMotion(3);
            for (int tick = 0; tick < tape.Count; tick++)
            {
                int source = Math.Max(0, tick - latency);
                bool missing = latency == 8 && source is >= 30 and <= 48;
                var original = new Vector3(.02f * tape[source], 0, 0);
                bool received = !missing && remote.Receive(original, 10 * source, latency * .01f, source >= 70);
                var position = remote.Advance(.01f);
                var pose = new MotionPose(tick, position, position + Vector3.UnitY, remote.ServerMilliseconds,
                    received && latency != 0 ? MotionChange.Correction : MotionChange.None,
                    tick < 70 ? new(2, 0, 0) : null, tick >= 70 ? new(1.4f, 0, 0) : null);
                history.Submit((ulong)tick + 1, pose);
                if (tick == 48 && missing) Check(pose.ServerMilliseconds == 290, "Missing packets retain server time");
            }
            bool once = true;
            for (ulong id = 1; id <= 100; id++)
            {
                var frame = Frame(id, id, id > 95 ? id == 100 ? .25 : .04 : .01);
                once &= history.Record(frame) && !history.Record(frame);
            }
            var stats = history.Read();
            Check(once && history.Count == 100 && history[25].Pose.InputTick == 25 &&
                history[25].DisplayedSequence == 24 && stats.Timing is { Count: 100, P95Milliseconds: 10, P99Milliseconds: 40 },
                $"Draw identifiers pair late metrics once, with independent callback counts (delay {latency})");
            Check(stats.MaxStepError > 0 && stats.ComparedSteps == 69 && stats.MaxCameraStep == stats.MaxStep &&
                stats.MaxStopMilliseconds > 0 && stats.UnsettledStops == 0 && (stats.Corrections > 0) == (latency != 0),
                $"Input replay captures errors and stop tail (delay {latency}, max error {stats.MaxStepError:F4}, stop {stats.MaxStopMilliseconds:F0} ms)");
        }

        history = new GameMotionHistory(3);
        for (ulong i = 1; i <= 5; ++i)
        {
            var position = Vector3.UnitX * (i == 3 ? 1 : i == 4 ? 100 : 2000);
            history.Submit(i, new((long)i, position, position,
                Change: i == 4 ? MotionChange.Teleport : i == 5 ? MotionChange.OriginShift : MotionChange.None));
            history.Record(Frame(i, i));
        }
        Check(history.Count == 3 && history[0].Sequence == 3 && history.Read() is
            { MaxStep: 0, MaxCameraStep: 0, Teleports: 1, OriginShifts: 1 }, "Discontinuities do not count as camera jumps");
        history.Reset();
        history.Submit(1, new(1, default, default));
        history.Submit(33, new(2, Vector3.One, default, StopTarget: default(Vector3)));
        Check(!history.Record(Frame(1, 1)) && history.Unmatched == 1 &&
            !history.Record(Frame(33, 2) with { PresentationReused = true }) && history.Record(Frame(33, 2)) &&
            history.Read() is { MaxStopMilliseconds: null, UnsettledStops: 1 }, "Skip overwritten or reused frames and report unfinished stops");
        history.Submit(34, new(3, Vector3.Zero, default));
        history.Record(Frame(34, 5));
        Check(history.Read().MaxStep == 0, "Sequence gaps never inflate movement");
        Throws<ArgumentOutOfRangeException>(() => history.Submit(1, new(0, new(float.NaN), default)), "Reject nonfinite motion");
        Throws<ArgumentOutOfRangeException>(() => _ = history[2], "Reject expired motion index");

        history.Reset();
        using var context = Context();
        for (int i = 0; i < 4; i++)
        {
            var pose = new MotionPose(i, i == 0 ? Vector3.UnitX : default, default, StopTarget: Vector3.Zero);
            using var data = Draw(context, ui => history.Submit(ui, pose));
            Check(data.DrawDataFrameId != 0 && history.Record(Frame(data.DrawDataFrameId, (ulong)i + 1)) &&
                history[history.Count - 1].Pose == pose, "Match a live UI draw identifier to its own pose");
            if (i == 2) Check(history.Read().MaxStopMilliseconds == 10, "Stop timing includes its start");
        }
        Check(history.Read() is { MaxStopMilliseconds: null, UnsettledStops: 1 },
            "Evicting the start of a stop cannot turn it into a zero-latency stop");
        history.Reset();
        history.Submit(1, new(0, Vector3.UnitX, default, StopTarget: Vector3.Zero));
        history.Submit(2, new(1, default, default, StopTarget: Vector3.Zero));
        history.Record(Frame(1, 1));
        history.Record(Frame(2, 3));
        Check(history.Read() is { MaxStopMilliseconds: null, UnsettledStops: 1 },
            "A missing presentation during one stop makes its duration unknown");

        static UiRendererFrameMetrics Frame(ulong id, ulong sequence, double dt = .01) =>
            new() { DrawDataFrameId = id, PresentationSequence = sequence, PresentationIntervalSeconds = dt,
                DisplayedSequence = sequence > 2 ? sequence - 2 : null };
    }
}
