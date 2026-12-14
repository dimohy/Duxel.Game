using System.Numerics;

namespace Duxel.Game;

/// <summary>Loop is periodic, PingPong returns to its starting point, Switch moves between two stable endpoints.</summary>
public enum MotionPlayback { Loop, PingPong, Switch }

/// <summary>Small replicated state. Keep the timestamp and starting phase when saving or joining mid-motion.</summary>
public readonly record struct MotionState(long EpochMilliseconds, float Phase = 0, bool Enabled = true);

/// <summary>Evaluate rotation about a pivot and/or linear displacement from a shared clock.
/// The track is independent of the renderer, world units, source of time and input binding.</summary>
public readonly record struct MotionTrack
{
    public MotionPlayback Playback { get; }
    public int DurationMilliseconds { get; }
    public Vector3 Pivot { get; }
    public Vector3 Axis { get; }
    public float Radians { get; }
    public Vector3 Displacement { get; }

    public MotionTrack(MotionPlayback playback, int durationMilliseconds, Vector3 pivot = default,
        Vector3 axis = default, float radians = 0, Vector3 displacement = default)
    {
        if (!Enum.IsDefined(playback)) throw new ArgumentOutOfRangeException(nameof(playback));
        if (durationMilliseconds <= 0) throw new ArgumentOutOfRangeException(nameof(durationMilliseconds));
        if (!float.IsFinite(pivot.LengthSquared())) throw new ArgumentOutOfRangeException(nameof(pivot));
        if (!float.IsFinite(displacement.LengthSquared())) throw new ArgumentOutOfRangeException(nameof(displacement));
        if (!float.IsFinite(radians)) throw new ArgumentOutOfRangeException(nameof(radians));
        if (!float.IsFinite(axis.LengthSquared()) || (radians != 0 && axis.LengthSquared() < 1e-12f))
            throw new ArgumentOutOfRangeException(nameof(axis));
        Playback = playback;
        DurationMilliseconds = durationMilliseconds;
        Pivot = pivot;
        Axis = radians == 0 ? Vector3.UnitY : Vector3.Normalize(axis);
        Radians = radians;
        Displacement = displacement;
    }

    /// <summary>Raw phase in [0,1]. A reversing switch continues from its current phase.</summary>
    public float PhaseAt(MotionState state, long nowMilliseconds)
    {
        if (DurationMilliseconds == 0) throw new InvalidOperationException("Initialize a motion track.");
        if (!(state.Phase >= 0 && state.Phase <= 1)) throw new ArgumentOutOfRangeException(nameof(state));
        double elapsed = Math.Max(0d, (double)nowMilliseconds - state.EpochMilliseconds) / DurationMilliseconds;
        if (Playback == MotionPlayback.Switch)
            return (float)Math.Clamp(state.Phase + (state.Enabled ? elapsed : -elapsed), 0, 1);
        double t = state.Phase + (state.Enabled ? elapsed : 0);
        return (float)(t - Math.Floor(t));
    }

    /// <summary>Return a new timestamped state only when the target actually changes.</summary>
    public MotionState SetEnabled(MotionState state, long nowMilliseconds, bool enabled)
        => enabled == state.Enabled ? state : new(nowMilliseconds, PhaseAt(state, nowMilliseconds), enabled);

    /// <summary>Switch and PingPong ease at the endpoints. A loop keeps a constant angular or linear speed.</summary>
    public float Sample(MotionState state, long nowMilliseconds)
    {
        float t = PhaseAt(state, nowMilliseconds);
        if (Playback == MotionPlayback.Loop) return t;
        if (Playback == MotionPlayback.PingPong) t = 1 - Math.Abs(2 * t - 1);
        return t * t * (3 - 2 * t);
    }

    public Matrix4x4 Transform(MotionState state, long nowMilliseconds)
    {
        float t = Sample(state, nowMilliseconds);
        if (Radians == 0) return Matrix4x4.CreateTranslation(Displacement * t);
        return Matrix4x4.CreateTranslation(-Pivot) * Matrix4x4.CreateFromAxisAngle(Axis, Radians * t)
            * Matrix4x4.CreateTranslation(Pivot + Displacement * t);
    }

    /// <summary>Offset repeated elements along a unit interval. Handles negative offsets and reverse flow.</summary>
    public static float Wrap(float phase, float offset)
    {
        float value = phase + offset;
        return value - MathF.Floor(value);
    }
}
