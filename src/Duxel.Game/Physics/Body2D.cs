using System.Numerics;
using Duxel.Core;

namespace Duxel.Game;

public enum Shape2D { Circle, Box }

/// <summary>Fixed-orientation body. Angles are radians, sizes are full extents. Zero mass means static.</summary>
public sealed class Body2D
{
    private float _angle, _restitution = .3f, _friction = .25f, _drag;
    private Vector2 _position, _velocity;

    internal int Id;
    internal PhysicsWorld2D? World;
    internal Vector2 Right { get; private set; } = Vector2.UnitX;
    internal Vector2 Down => new(-Right.Y, Right.X);
    public Shape2D Shape { get; }
    public Vector2 HalfSize { get; }
    public float Mass { get; }
    internal float InverseMass { get; }
    public bool IsStatic => Mass == 0;
    public bool IsSensor { get; set; }
    public bool Enabled { get; set; } = true;
    public uint Layer { get; set; } = 1;
    public uint Mask { get; set; } = uint.MaxValue;

    public Vector2 Position
    {
        get => _position;
        set => _position = Valid(value) ? value : throw new ArgumentOutOfRangeException(nameof(value));
    }

    public Vector2 Velocity
    {
        get => _velocity;
        set => _velocity = Valid(value) ? value : throw new ArgumentOutOfRangeException(nameof(value));
    }

    public float Angle
    {
        get => _angle;
        set
        {
            if (!float.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value));
            _angle = value;
            Right = new(MathF.Cos(value), MathF.Sin(value));
        }
    }

    public float Restitution
    {
        get => _restitution;
        set => _restitution = value is >= 0 and <= 1 ? value : throw new ArgumentOutOfRangeException(nameof(value));
    }

    public float Friction
    {
        get => _friction;
        set => _friction = value is >= 0 and <= 1 ? value : throw new ArgumentOutOfRangeException(nameof(value));
    }

    public float LinearDrag
    {
        get => _drag;
        set => _drag = float.IsFinite(value) && value >= 0 ? value : throw new ArgumentOutOfRangeException(nameof(value));
    }

    public UiRect Bounds
    {
        get
        {
            Vector2 r = Shape == Shape2D.Circle ? HalfSize :
                Vector2.Abs(Right) * HalfSize.X + Vector2.Abs(Down) * HalfSize.Y;
            return new(Position.X - r.X, Position.Y - r.Y, 2 * r.X, 2 * r.Y);
        }
    }

    private static bool Valid(Vector2 v) => float.IsFinite(v.X) && float.IsFinite(v.Y);

    private Body2D(Shape2D shape, Vector2 center, Vector2 half, float mass)
    {
        if (!Valid(half) || half.X <= 0 || half.Y <= 0) throw new ArgumentOutOfRangeException(nameof(half));
        if (!float.IsFinite(mass) || mass < 0 || (mass > 0 && !float.IsFinite(1 / mass)))
            throw new ArgumentOutOfRangeException(nameof(mass));
        Position = center;
        Shape = shape;
        HalfSize = half;
        Mass = mass;
        InverseMass = mass > 0 ? 1 / mass : 0;
    }

    public static Body2D Circle(Vector2 center, float radius, float mass = 0) =>
        new(Shape2D.Circle, center, new(radius), mass);
    public static Body2D Box(Vector2 center, Vector2 size, float mass = 0, float angle = 0) =>
        new(Shape2D.Box, center, size * .5f, mass) { Angle = angle };

    public void Impulse(Vector2 impulse)
    {
        if (!IsStatic) Velocity += impulse * InverseMass;
    }
}

public enum ContactPhase { Enter, Stay, Exit }

/// <summary>Normal points from A towards B. ApproachSpeed is positive before impact.</summary>
public readonly record struct Contact2D(Body2D A, Body2D B, Vector2 Normal, float Depth,
    float ApproachSpeed, ContactPhase Phase)
{
    public Body2D? Other(Body2D body) => body == A ? B : body == B ? A : null;
}
