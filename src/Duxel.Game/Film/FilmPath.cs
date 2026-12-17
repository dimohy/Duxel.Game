using System.Numerics;
using System.Runtime.InteropServices;

namespace Duxel.Game;

/// <summary>A reusable single contour in scene units. Fill closes the contour automatically.</summary>
public sealed class FilmPath
{
    private readonly List<Vector2> _points = [];
    public ReadOnlySpan<Vector2> Points => CollectionsMarshal.AsSpan(_points);
    public bool Closed { get; private set; }

    public FilmPath MoveTo(Vector2 point)
    {
        _points.Clear();
        Closed = false;
        _points.Add(point);
        return this;
    }

    /// <summary>Start a closed, axis-aligned contour. Radii are top left, top right, bottom right, bottom left.</summary>
    public FilmPath RoundedRectangle(Vector2 topLeft, Vector2 bottomRight, Vector4 radii)
    {
        float x = topLeft.X, y = topLeft.Y, u = bottomRight.X, v = bottomRight.Y;
        float a = radii.X, b = radii.Y, c = radii.Z, d = radii.W;
        if (!float.IsFinite(x + y + u + v + a + b + c + d) || !(u > x && v > y) ||
            a < 0 || b < 0 || c < 0 || d < 0 ||
            Math.Max(a+b, c+d) > u-x || Math.Max(a+d, b+c) > v-y)
            throw new ArgumentException("Use positive bounds and non-overlapping, nonnegative corners.");
        const float k = .55228475f;
        MoveTo(new(x+a, y)).LineTo(new(u-b, y));
        if (b > 0) CubicTo(new(u-b+k*b, y),new(u, y+b-k*b),new(u,y+b));
        LineTo(new(u,v-c));
        if (c > 0) CubicTo(new(u,v-c+k*c),new(u-c+k*c,v),new(u-c,v));
        LineTo(new(x+d,v));
        if (d > 0) CubicTo(new(x+d-k*d,v),new(x,v-d+k*d),new(x,v-d));
        LineTo(new(x,y+a));
        if (a > 0) CubicTo(new(x,y+a-k*a),new(x+a-k*a,y),new(x+a,y));
        Close();
        return this;
    }

    public FilmPath LineTo(Vector2 point)
    {
        if (_points.Count == 0 || Closed) throw new InvalidOperationException("Start a contour with MoveTo.");
        _points.Add(point);
        return this;
    }

    public FilmPath QuadTo(Vector2 control, Vector2 end)
    {
        var start = Last();
        return CubicTo((start + control * 2) / 3, (end + control * 2) / 3, end);
    }

    /// <summary>Subdivide until the curve lies within a quarter of a scene unit of its chord.</summary>
    public FilmPath CubicTo(Vector2 a, Vector2 b, Vector2 end)
    {
        Flatten(Last(), a, b, end, 0);
        return this;
    }

    private void Flatten(Vector2 p, Vector2 a, Vector2 b, Vector2 q, int level)
    {
        if (level >= 12 || Math.Max((3 * a - 2 * p - q).LengthSquared(), (3 * b - 2 * q - p).LengthSquared()) <= .5625f)
        {
            _points.Add(q);
            return;
        }
        var left = (p + a) * .5f;
        var mid = (a + b) * .5f;
        var right = (b + q) * .5f;
        var u = (left + mid) * .5f;
        var v = (mid + right) * .5f;
        var center = (u + v) * .5f;
        Flatten(p, left, u, center, level + 1);
        Flatten(center, v, right, q, level + 1);
    }

    private Vector2 Last() => _points.Count > 0 && !Closed ? _points[^1] :
        throw new InvalidOperationException("Start a contour with MoveTo.");

    public void Close()
    {
        _ = Last();
        Closed = true;
    }
}
