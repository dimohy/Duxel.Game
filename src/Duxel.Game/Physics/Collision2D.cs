using System.Numerics;

namespace Duxel.Game;

/// <summary>Intersection tests for circles and oriented rectangles, including containment.</summary>
public static class Collision2D
{
    public static bool Intersect(Body2D a, Body2D b, out Vector2 normal, out float depth)
    {
        if (a.Shape == Shape2D.Circle)
        {
            if (b.Shape == Shape2D.Box) return CircleBox(a, b, out normal, out depth);
            var delta = b.Position - a.Position;
            float distance = delta.Length();
            normal = distance > 0 ? delta / distance : Vector2.UnitX;
            depth = a.HalfSize.X + b.HalfSize.X - distance;
            return depth >= 0;
        }
        if (b.Shape == Shape2D.Circle)
        {
            bool hit = CircleBox(b, a, out normal, out depth);
            normal = -normal;
            return hit;
        }
        return Boxes(a, b, out normal, out depth);
    }

    private static bool CircleBox(Body2D circle, Body2D box, out Vector2 normal, out float depth)
    {
        Vector2 d = circle.Position - box.Position;
        Vector2 local = new(Vector2.Dot(d, box.Right), Vector2.Dot(d, box.Down));
        var offset = Vector2.Clamp(local, -box.HalfSize, box.HalfSize) - local;
        float distance = offset.Length();
        if (distance > 0)
        {
            normal = (offset.X * box.Right + offset.Y * box.Down) / distance;
            depth = circle.HalfSize.X - distance;
        }
        else
        {
            // The center lies inside the box. Push it past the nearest face.
            var margin = box.HalfSize - Vector2.Abs(local);
            bool horizontal = margin.X < margin.Y;
            normal = horizontal ? (local.X < 0 ? box.Right : -box.Right) : (local.Y < 0 ? box.Down : -box.Down);
            depth = circle.HalfSize.X + MathF.Min(margin.X, margin.Y);
        }
        return depth >= 0;
    }

    private static bool Boxes(Body2D a, Body2D b, out Vector2 normal, out float depth)
    {
        static float Radius(Body2D shape, Vector2 axis) =>
            MathF.Abs(Vector2.Dot(shape.Right, axis)) * shape.HalfSize.X +
            MathF.Abs(Vector2.Dot(shape.Down, axis)) * shape.HalfSize.Y;

        ReadOnlySpan<Vector2> axes = [a.Right, a.Down, b.Right, b.Down];
        var offset = b.Position - a.Position;
        depth = float.PositiveInfinity;
        normal = default;
        foreach (var axis in axes)
        {
            float distance = Vector2.Dot(offset, axis);
            float overlap = Radius(a, axis) + Radius(b, axis) - MathF.Abs(distance);
            if (overlap >= depth) continue;
            depth = overlap;
            normal = distance < 0 ? -axis : axis;
            if (overlap < 0) return false;
        }
        return true;
    }
}
