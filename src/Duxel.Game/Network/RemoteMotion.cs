using System.Numerics;
namespace Duxel.Game;

/// <summary>Display-only dead reckoning for remote entities. Uses server sample time, not packet spacing.
/// Never changes an authoritative position. Teleports and idle samples cancel prediction.</summary>
public sealed class RemoteMotion(float maxSpeed, float horizon = .12f)
{
    private long _time = -1;
    private Vector3 _sample;
    private Vector3 _velocity;
    private float _since;
    private float _lead;

    public Vector3 Position { get; private set; }
    public Vector3 Velocity => _velocity;
    public bool Snapped { get; private set; }
    /// <summary>Time of the last accepted sample. Old packets never move the diagnostic clock back.</summary>
    public long? ServerMilliseconds => _time < 0 ? null : _time;

    public bool Receive(Vector3 position, long serverMilliseconds, float ageSeconds, bool stopped = false)
    {
        if (!float.IsFinite(position.LengthSquared()) || !float.IsFinite(ageSeconds) || ageSeconds < 0 ||
            serverMilliseconds < 0 || !(maxSpeed > 0 && float.IsFinite(maxSpeed)) || !(horizon is > 0 and <= 1))
            throw new ArgumentOutOfRangeException(nameof(position));
        if (serverMilliseconds <= _time) return false;
        float elapsed = (serverMilliseconds - _time) * .001f;
        var velocity = (position - _sample) / elapsed;
        Snapped = _time < 0 || elapsed > .5f || velocity.LengthSquared() > maxSpeed * maxSpeed;
        if (Snapped) Position = position;
        _velocity = stopped || Snapped ? Vector3.Zero : velocity;
        _sample = position;
        _time = serverMilliseconds;
        _lead = Math.Min(horizon, ageSeconds);
        _since = 0;
        return true;
    }

    public Vector3 Advance(float seconds, Func<Vector3, Vector3, Vector3>? constrain = null)
    {
        if (seconds < 0 || !float.IsFinite(seconds)) throw new ArgumentOutOfRangeException(nameof(seconds));
        _since += seconds;
        float lookAhead = Math.Min(horizon, _lead + _since);
        var target = _sample + _velocity * lookAhead;
        if (constrain != null && _velocity != Vector3.Zero) target = constrain(_sample, target);
        Position = Vector3.Lerp(Position, target, 1 - MathF.Exp(-seconds * 26));
        return Position;
    }
}
