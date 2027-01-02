using System.Numerics;
using Duxel.Game;

internal static partial class Program
{
    private static void MotionTests()
    {
        MotionHistoryTests();
        MotionCueTests();
        const long epoch = 1800000000000;
        MotionState running = new(epoch);
        Vector3 pin = new(8, 2, -4);
        var spin = new MotionTrack(MotionPlayback.Loop, 4000, pin, new(0, 0, 5), MathF.Tau);
        var matrix = spin.Transform(running, epoch + 1000);
        Check(Vector3.Distance(Vector3.Transform(pin, matrix), pin) < .0001f &&
            Vector3.Distance(Vector3.Transform(pin + Vector3.UnitX, matrix), pin + Vector3.UnitY) < .0001f,
            "Turn an arbitrary object about its fixed pivot");
        Check(spin.Transform(running, epoch + 4000L * 123456 + 1000) == matrix,
            "A late observer reconstructs the same phase without integrating frames");
        var pause = spin.SetEnabled(running, epoch + 1000, false);
        var resume = spin.SetEnabled(pause, epoch + 8500, true);
        Check(spin.Transform(pause, epoch + 8200) == matrix && spin.Sample(resume, epoch + 9500) == .5f,
            "Stop and resume a periodic track without jumping");
        var toggle = new MotionTrack(MotionPlayback.Switch, 1000, displacement: new(3, 0, 0));
        var reverse = toggle.SetEnabled(running, epoch + 300, false);
        Check(toggle.Transform(running, epoch + 300) == toggle.Transform(reverse, epoch + 300)
            && toggle.Sample(reverse, epoch + 601) == 0 && toggle.Sample(running, epoch + 5000) == 1,
            "Reverse an opening switch from the displayed position and stop at both endpoints");
        var wave = new MotionTrack(MotionPlayback.PingPong, 1000);
        Check(wave.Sample(running, epoch + 250) == .5f && wave.Sample(running, epoch + 500) == 1 &&
            wave.Sample(running, epoch + 750) == .5f && wave.Sample(running, epoch + 1000) == 0,
            "Ping-pong uses one round trip per period");
        Check(MotionTrack.Wrap(.125f, -.25f) == .875f && MotionTrack.Wrap(.75f, 1.5f) == .25f, "Signed wrapping offsets");
        Throws<ArgumentOutOfRangeException>(() => new MotionTrack(MotionPlayback.Loop, 0), "Reject zero period");
        Throws<ArgumentOutOfRangeException>(() => new MotionTrack(MotionPlayback.Switch, 1000, radians: 1), "Reject missing rotation axis");
        Throws<ArgumentOutOfRangeException>(() => spin.Sample(new(epoch, float.NaN), epoch), "Reject invalid network state");
    }

    private static void MotionCueTests()
    {
        var loop = new MotionTrack(MotionPlayback.Loop, 400);
        var cues = new MotionCueCursor(loop, [30, 200, 400]);
        List<MotionCue> hits = [];
        const long epoch = 1_800_000_000_000;
        foreach (int rate in new[] { 30, 60, 120 })
        {
            hits.Clear();
            cues.Start(new(epoch));
            for (int frame = 0; frame <= rate * 2; ++frame)
            {
                long now = epoch + frame * 1000 / rate;
                if (now - epoch is > 100 and < 350) continue;
                cues.Advance(now, hits.Add, 300);
                cues.Advance(now, hits.Add);
                cues.Advance(now - 1, hits.Add);
            }
            Check(hits.Count == 15 && hits.Select((hit, i) => hit.Index == i % 3 && hit.Cycle == i / 3 &&
                hit.Milliseconds == epoch + 400 * (i / 3) + ((i % 3) switch { 0 => 30, 1 => 200, _ => 400 })).All(x => x),
                $"Effects fire once per marker across a pause at {rate} Hz");
        }
        hits.Clear();
        cues.Start(new(epoch), epoch + 200);
        cues.Advance(epoch + 430, hits.Add);
        Check(hits.SequenceEqual([new MotionCue(2, 0, epoch + 400), new(0, 1, epoch + 430)]),
            "Joining at impact skips old sounds and distinguishes cycles");
        hits.Clear();
        cues.Advance(epoch + 4000000, hits.Add, 0);
        Check(hits is [{ Cycle: 9999, Index: 2 }], "Skip stale cues without iterating every missed cycle");
        cues.Start(new(epoch, 0, false));
        cues.Advance(epoch + 400, hits.Add);
        Check(hits.Count == 1, "A stopped loop emits no cues");
        hits.Clear();
        var action = new MotionCueCursor(new(MotionPlayback.Switch, 1000), [0, 100, 300, 1000]);
        action.Start(new(epoch, .3f, false));
        action.Advance(epoch + 300, hits.Add, 500);
        Check(hits.SequenceEqual([new MotionCue(1, 0, epoch + 200), new(0, 0, epoch + 300)]),
            "Reverse from a replicated phase without repeating the cue at the turn");
        action.Start(new(epoch));
        hits.Clear();
        action.Advance(epoch + 1100, x => { hits.Add(x); action.Cancel(); }, 1200);
        action.Advance(epoch + 1200, hits.Add);
        Check(hits is [{ Index: 1 }], "Cancel a one-shot even while catching up");
        Throws<ArgumentOutOfRangeException>(() => new MotionCueCursor(loop, [80, 40]), "Cue offsets must increase");
    }
}
