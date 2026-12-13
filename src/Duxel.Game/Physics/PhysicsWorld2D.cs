using System.Numerics;
using System.Runtime.InteropServices;

namespace Duxel.Game;

/// <summary>Discrete 2D translation solver. Use fixed time steps and enough substeps
/// to keep fast bodies from crossing a collider between samples.</summary>
public sealed class PhysicsWorld2D
{
    private readonly List<Body2D> _bodies = [];
    private readonly SpatialGrid _grid;
    private readonly List<int> _candidates = [];
    private readonly List<Contact2D> _events = [];
    private Dictionary<(int, int), Contact2D> _last = new(), _current = new();
    private int _next;

    public PhysicsWorld2D(float cellSize = 64) => _grid = new(cellSize);
    public Vector2 Gravity { get; set; }
    public int Count => _bodies.Count;
    public int PairTests { get; private set; }
    /// <summary>One event per pair touched during this step. Exits follow on the first step with no contact.</summary>
    public ReadOnlySpan<Contact2D> Contacts => CollectionsMarshal.AsSpan(_events);

    public Body2D Add(Body2D body)
    {
        ArgumentNullException.ThrowIfNull(body);
        if (body.World != null) throw new InvalidOperationException("This body already belongs to a world.");
        body.Id = checked(++_next);
        body.World = this;
        _bodies.Add(body);
        return body;
    }

    public bool Remove(Body2D body)
    {
        if (body.World != this) return false;
        _bodies.Remove(body);
        body.World = null;
        return true;
    }

    public void Step(float seconds, int substeps = 1)
    {
        if (!float.IsFinite(seconds) || seconds <= 0) throw new ArgumentOutOfRangeException(nameof(seconds));
        if (substeps is < 1 or > 64) throw new ArgumentOutOfRangeException(nameof(substeps));
        if (!float.IsFinite(Gravity.X) || !float.IsFinite(Gravity.Y)) throw new InvalidOperationException("Invalid gravity.");
        PairTests = 0;
        _events.Clear();
        _current.Clear();
        float step = seconds / substeps;
        for (int iteration = 0; iteration < substeps; iteration++)
        {
            _grid.Clear();
            for (int i = 0; i < _bodies.Count; i++)
            {
                var body = _bodies[i];
                if (!body.Enabled) continue;
                if (!body.IsStatic)
                {
                    body.Velocity = (body.Velocity + Gravity * step) / (1 + body.LinearDrag * step);
                    body.Position += body.Velocity * step;
                }
                _grid.Set(i, body.Bounds);
            }
            for (int i = 0; i < _bodies.Count; i++)
            {
                var a = _bodies[i];
                if (a.IsStatic || !a.Enabled) continue;
                _grid.Query(a.Bounds, _candidates);
                foreach (int j in _candidates)
                {
                    var b = _bodies[j];
                    if ((!b.IsStatic && j <= i) || (a.Mask & b.Layer) == 0 || (b.Mask & a.Layer) == 0) continue;
                    PairTests++;
                    if (!Collision2D.Intersect(a, b, out var normal, out float depth)) continue;
                    float approach = Vector2.Dot(a.Velocity - b.Velocity, normal);
                    var pair = (a.Id, b.Id);
                    if (!_current.TryGetValue(pair, out var old) || approach > old.ApproachSpeed)
                    {
                        var phase = _last.ContainsKey(pair) ? ContactPhase.Stay : ContactPhase.Enter;
                        _current[pair] = new(a, b, normal, depth, MathF.Max(0, approach), phase);
                    }
                    if (a.IsSensor || b.IsSensor) continue;
                    Resolve(a, b, normal, depth, approach);
                    _grid.Set(i, a.Bounds);
                    if (!b.IsStatic) _grid.Set(j, b.Bounds);
                }
            }
        }
        foreach (var contact in _current.Values) _events.Add(contact);
        foreach (var (pair, old) in _last)
            if (!_current.ContainsKey(pair))
                _events.Add(old with { Phase = ContactPhase.Exit, Depth = 0, ApproachSpeed = 0 });
        (_last, _current) = (_current, _last);
    }

    private static void Resolve(Body2D a, Body2D b, Vector2 normal, float depth, float approach)
    {
        float reduced = 1 / (a.InverseMass + b.InverseMass);
        var separate = normal * (MathF.Max(0, depth - .0001f) * reduced);
        a.Position -= separate * a.InverseMass;
        b.Position += separate * b.InverseMass;
        if (approach <= 0) return;
        float impulse = approach * (1 + MathF.Min(a.Restitution, b.Restitution)) * reduced;
        Vector2 tangent = new(-normal.Y, normal.X);
        float limit = impulse * MathF.Sqrt(a.Friction * b.Friction);
        float slide = Vector2.Dot(a.Velocity - b.Velocity, tangent) * reduced;
        var transfer = normal * impulse + tangent * Math.Clamp(slide, -limit, limit);
        a.Impulse(-transfer);
        b.Impulse(transfer);
    }
}
