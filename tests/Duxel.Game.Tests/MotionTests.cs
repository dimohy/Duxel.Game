using System.Numerics;
using Duxel.Game;

internal static partial class Program
{
    private static void MotionTests()
    {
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
}
