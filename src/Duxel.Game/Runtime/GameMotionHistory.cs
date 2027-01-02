using System.Numerics;
using Duxel.Core;

namespace Duxel.Game;

[Flags]
public enum MotionChange
{
    None = 0,
    Correction = 1,
    Teleport = 2,
    OriginShift = 4
}

/// <summary>State actually drawn, in the same coordinates for the actor and camera.
/// Set ExpectedVelocity only for constant-speed intervals. Supply StopTarget on every
/// frame of a stop to measure how long the displayed actor takes to settle.</summary>
public readonly record struct MotionPose(long InputTick, Vector3 Position, Vector3 Camera,
    long? ServerMilliseconds = null, MotionChange Change = MotionChange.None,
    Vector3? ExpectedVelocity = null, Vector3? StopTarget = null);

/// <summary>A successful presentation matched to its own draw data. DisplayedSequence is a
/// separate, possibly lagging callback counter, not a measurement of input-to-display time.</summary>
public readonly record struct MotionFrame(ulong DrawId, ulong Sequence, ulong? DisplayedSequence,
    double IntervalSeconds, MotionPose Pose);

/// <summary>Distances in scene units. Stop times start at the first submitted stop pose.
/// An interrupted or still unsettled stop is not a zero-latency sample.</summary>
public readonly record struct MotionStats(GameFrameStats Timing, float MaxStep, float MaxCameraStep,
    float MaxStepError, int ComparedSteps, int Corrections, int Teleports, int OriginShifts,
    double? MaxStopMilliseconds, int UnsettledStops);

/// <summary>Optional bounded trace for one actor and camera. Use on the render thread.
/// Submit the pose with GetDrawDataFrameId during presentation and pass the same metrics
/// stream the profiler consumes to Record. No recorder or per-frame work is required in normal play.</summary>
public sealed class GameMotionHistory
{
    private readonly (ulong Id, MotionPose Pose)[] _pending;
    private readonly MotionFrame[] _frames;
    private readonly GameFrameHistory _timing;
    private int _next;
    private ulong _last;
    private Vector3? _evictedTarget;

    public GameMotionHistory(int capacity = 240)
    {
        _timing = new(capacity);
        _frames = new MotionFrame[capacity];
        _pending = new (ulong, MotionPose)[Math.Clamp(capacity, 32, 1024)];
    }

    public int Count { get; private set; }
    public ulong Unmatched { get; private set; }

    /// <summary>Retained samples in presentation order, oldest first.</summary>
    public MotionFrame this[int index] => (uint)index < (uint)Count
        ? _frames[(_next + _frames.Length - Count + index) % _frames.Length]
        : throw new ArgumentOutOfRangeException(nameof(index));

    public void Reset()
    {
        Array.Clear(_pending);
        _next = Count = 0;
        _last = Unmatched = 0;
        _evictedTarget = null;
    }

    /// <summary>Call from the scene's draw callback. Input or measurement passes do not submit a pose.</summary>
    public void Submit(UiImmediateContext ui, in MotionPose pose)
    {
        ArgumentNullException.ThrowIfNull(ui);
        if (ui.IsPresentationPass) Submit(ui.GetDrawDataFrameId(), pose);
    }

    public void Submit(ulong drawId, in MotionPose pose)
    {
        ArgumentOutOfRangeException.ThrowIfZero(drawId);
        if (pose.InputTick < 0 || pose.ServerMilliseconds < 0 || !Finite(pose.Position) || !Finite(pose.Camera) ||
            !Finite(pose.ExpectedVelocity.GetValueOrDefault()) || !Finite(pose.StopTarget.GetValueOrDefault()))
            throw new ArgumentOutOfRangeException(nameof(pose));
        _pending[drawId % (ulong)_pending.Length] = (drawId, pose);
        static bool Finite(Vector3 value) => float.IsFinite(value.LengthSquared());
    }

    /// <summary>Skip reused, duplicate and out-of-order presentations. A missing association
    /// never borrows the latest pose. Reset when changing the renderer or its sequence.</summary>
    public bool Record(in UiRendererFrameMetrics frame)
    {
        if (frame.PresentationReused || frame.PresentationSequence <= _last) return false;
        _last = frame.PresentationSequence;
        ref var entry = ref _pending[frame.DrawDataFrameId % (ulong)_pending.Length];
        if (entry.Id == 0 || entry.Id != frame.DrawDataFrameId) { Unmatched++; return false; }
        if (Count == _frames.Length) _evictedTarget = _frames[_next].Pose.StopTarget;
        _frames[_next] = new(entry.Id, _last, frame.DisplayedSequence, frame.PresentationIntervalSeconds, entry.Pose);
        entry = default;
        _next = (_next + 1) % _frames.Length;
        if (Count < _frames.Length) Count++;
        return true;
    }

    public MotionStats Read(float stopTolerance = .01f)
    {
        if (!(stopTolerance >= 0 && float.IsFinite(stopTolerance)))
            throw new ArgumentOutOfRangeException(nameof(stopTolerance));
        _timing.Reset();
        float step = 0, camera = 0, error = 0;
        int compared = 0, corrections = 0, teleports = 0, shifts = 0, unsettled = 0;
        double? maxStop = null, settled = null;
        double elapsed = 0;
        Vector3? target = null;
        bool incomplete = false;
        MotionFrame prev = default;
        for (int i = 0; i < Count; i++)
        {
            var current = this[i];
            var pose = current.Pose;
            double seconds = current.IntervalSeconds;
            _timing.Record(seconds);
            if ((pose.Change & MotionChange.Correction) != 0) corrections++;
            if ((pose.Change & MotionChange.Teleport) != 0) teleports++;
            if ((pose.Change & MotionChange.OriginShift) != 0) shifts++;
            bool continuous = i > 0 && current.Sequence - prev.Sequence == 1 && seconds is > 0 and < double.PositiveInfinity &&
                (pose.Change & (MotionChange.Teleport | MotionChange.OriginShift)) == 0;
            if (continuous)
            {
                Vector3 delta = pose.Position - prev.Pose.Position;
                step = Math.Max(step, delta.Length());
                camera = Math.Max(camera, Vector3.Distance(pose.Camera, prev.Pose.Camera));
                if (pose.ExpectedVelocity is { } velocity)
                {
                    error = Math.Max(error, Vector3.Distance(delta, velocity * (float)seconds));
                    compared++;
                }
            }
            if (target != pose.StopTarget)
            {
                FinishStop();
                target = pose.StopTarget;
                elapsed = 0;
                settled = null;
                incomplete = i == 0 && target == _evictedTarget;
            }
            else if (!continuous) incomplete = true;
            else elapsed += seconds;
            if (target is { } stop)
            {
                if (Vector3.Distance(stop, pose.Position) <= stopTolerance) settled ??= elapsed;
                else settled = null;
            }
            prev = current;
        }
        FinishStop();
        return new(_timing.Read(), step, camera, error, compared, corrections, teleports, shifts, maxStop, unsettled);

        void FinishStop()
        {
            if (target == null) return;
            if (!incomplete && settled is { } seconds) maxStop = Math.Max(maxStop ?? 0, seconds * 1000);
            else unsettled++;
        }
    }
}
