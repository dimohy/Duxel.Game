using System.Numerics;

namespace Duxel.Game.PathTracing;

/// <summary>One lamp as the paths see it.</summary>
internal struct PathLamp
{
    public Vector3 Center, Forward, Right, Up, Radiance;
    public float Width, Height, Area, Reach, Power;
    public int Round;

    /// <summary>Below this solid angle points are chosen on the area, because the angles get too inexact.</summary>
    private const float Small = 2e-3f;

    /// <summary>An estimate of how much light arrives. Zero only if none can arrive. A zero normal accepts every direction.</summary>
    public readonly float Weigh(Vector3 from, Vector3 normal)
    {
        var to = Center - from;
        float front = -Vector3.Dot(to, Forward), above = Vector3.Dot(to, normal) + Reach;
        if (front <= 0 || above <= 0) return 0;
        float square = to.LengthSquared(), distance = MathF.Sqrt(square);
        float turned = MathF.Min(1, front / distance + .1f), raised = normal == Vector3.Zero ? 1 : MathF.Min(1, above / distance);
        return Power * turned * raised / (square + Reach * Reach);
    }

    /// <summary>Whether the ray meets the bright side, and where.</summary>
    public readonly bool Meets(Vector3 from, Vector3 direction, float far, out float distance)
    {
        float facing = -Vector3.Dot(direction, Forward);
        distance = 0;
        if (facing <= 1e-6f) return false;
        distance = Vector3.Dot(from - Center, Forward) / facing;
        if (distance <= 0 || distance >= far) return false;
        var at = from + direction * distance - Center;
        float x = Vector3.Dot(at, Right) / (Width * .5f), y = Vector3.Dot(at, Up) / (Height * .5f);
        return Round != 0 ? x * x + y * y <= 1 : MathF.Abs(x) <= 1 && MathF.Abs(y) <= 1;
    }

    /// <summary>Choose a point on the lamp. The density is per solid angle.</summary>
    public readonly Vector3 Pick(Vector3 from, Vector2 random, out float density)
    {
        if (Round == 0)
        {
            var window = new Window(this, from);
            if (window.Angle > Small)
            {
                density = 1 / window.Angle;
                return from + window.Pick(random, this);
            }
        }
        Vector2 on;
        if (Round != 0)
        {
            float r = MathF.Sqrt(random.X) * .5f, turn = 2 * MathF.PI * random.Y;
            on = new(r * MathF.Cos(turn), r * MathF.Sin(turn));
        }
        else on = random - new Vector2(.5f);
        var point = Center + Right * (on.X * Width) + Up * (on.Y * Height);
        density = OnArea(from, point);
        return point;
    }

    /// <summary>The density of Pick for a point on the lamp.</summary>
    public readonly float Density(Vector3 from, Vector3 point)
    {
        if (Round == 0)
        {
            float angle = new Window(this, from).Angle;
            if (angle > Small) return 1 / angle;
        }
        return OnArea(from, point);
    }

    private readonly float OnArea(Vector3 from, Vector3 point)
    {
        var to = point - from;
        float square = to.LengthSquared(), facing = -Vector3.Dot(to, Forward) / MathF.Sqrt(square);
        return facing <= 0 ? 0 : square / (facing * Area);
    }

    /// <summary>A rectangle as part of the view around a point. Carlos Ureña and others, "An Area-Preserving Parametrization for
    /// Spherical Rectangles" (2013).</summary>
    private readonly struct Window
    {
        private readonly float _left, _right, _low, _high, _depth, _first, _second, _start;
        public readonly float Angle;

        public Window(in PathLamp lamp, Vector3 from)
        {
            var to = lamp.Center - from;
            float x = Vector3.Dot(to, lamp.Right), y = Vector3.Dot(to, lamp.Up);
            _left = x - lamp.Width * .5f;
            _right = x + lamp.Width * .5f;
            _low = y - lamp.Height * .5f;
            _high = y + lamp.Height * .5f;
            _depth = -MathF.Abs(Vector3.Dot(to, lamp.Forward));
            float square = _depth * _depth;
            float n0 = -_low / MathF.Sqrt(square + _low * _low), n1 = _right / MathF.Sqrt(square + _right * _right);
            float n2 = _high / MathF.Sqrt(square + _high * _high), n3 = -_left / MathF.Sqrt(square + _left * _left);
            _first = n0;
            _second = n2;
            _start = 2 * MathF.PI - Arc(-n2 * n3) - Arc(-n3 * n0);
            Angle = Arc(-n0 * n1) + Arc(-n1 * n2) - _start;
        }

        private static float Arc(float cosine) => MathF.Acos(Math.Clamp(cosine, -1f, 1f));

        public Vector3 Pick(Vector2 random, in PathLamp lamp)
        {
            float turn = random.X * Angle + _start, sine = MathF.Sin(turn);
            if (MathF.Abs(sine) < 1e-9f) sine = 1e-9f;
            float f = (MathF.Cos(turn) * _first - _second) / sine;
            float cosine = 1 / MathF.Sqrt(MathF.Max(1e-20f, f * f + _first * _first));
            cosine = Math.Clamp(f > 0 ? cosine : -cosine, -1f, 1f);
            float x = Math.Clamp(-(cosine * _depth) / MathF.Max(1e-7f, MathF.Sqrt(1 - cosine * cosine)), _left, _right);
            float reach = MathF.Sqrt(x * x + _depth * _depth);
            float low = _low / MathF.Sqrt(reach * reach + _low * _low), high = _high / MathF.Sqrt(reach * reach + _high * _high);
            float h = low + random.Y * (high - low);
            float y = h * h < 1 - 1e-6f ? h * reach / MathF.Sqrt(1 - h * h) : _high;
            // The lamp shines against its own Forward, so the point lies on that side.
            return lamp.Right * x + lamp.Up * y + lamp.Forward * _depth;
        }
    }
}
