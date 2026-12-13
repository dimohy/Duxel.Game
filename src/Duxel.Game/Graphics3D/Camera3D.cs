using System.Numerics;
using Duxel.Core;

namespace Duxel.Game;

public readonly record struct Ray3D(Vector3 Origin, Vector3 Direction)
{
    public Vector3 At(float distance) => Origin + distance * Direction;

    public bool Intersect(Plane plane, out Vector3 point)
    {
        point = default;
        float denominator = Vector3.Dot(plane.Normal, Direction);
        if (Math.Abs(denominator) < 1e-6f) return false;
        float distance = -Plane.DotCoordinate(plane, Origin) / denominator;
        if (!(distance >= 0) || !float.IsFinite(distance)) return false;
        point = At(distance);
        return true;
    }
}

/// <summary>Right-handed camera with a Y-up world and a top-left screen origin.</summary>
public readonly struct Camera3D
{
    public Vector3 Eye { get; }
    public UiRect Viewport { get; }
    public Matrix4x4 ViewProjection { get; }
    public Matrix4x4 Inverse { get; }

    public Camera3D(UiRect viewport, Vector3 eye, Vector3 target, Vector3 up, Matrix4x4 projection)
    {
        if (viewport.Width <= 0 || viewport.Height <= 0 || !float.IsFinite(viewport.Width + viewport.Height)
            || !float.IsFinite(viewport.X) || !float.IsFinite(viewport.Y))
            throw new ArgumentOutOfRangeException(nameof(viewport));
        Eye = eye;
        Viewport = viewport;
        ViewProjection = Matrix4x4.CreateLookAt(eye, target, up) * projection;
        if (!float.IsFinite(ViewProjection.GetDeterminant()) || !Matrix4x4.Invert(ViewProjection, out var inverse))
            throw new ArgumentException("Camera basis or projection is degenerate.");
        Inverse = inverse;
    }

    public static Camera3D Perspective(UiRect viewport, Vector3 eye, Vector3 target, float fovRadians = MathF.PI / 3,
        float near = .1f, float far = 500) =>
        new(viewport, eye, target, Vector3.UnitY,
            Matrix4x4.CreatePerspectiveFieldOfView(fovRadians, viewport.Width / viewport.Height, near, far));

    public static Camera3D Orthographic(UiRect viewport, Vector3 eye, Vector3 target, float height,
        float near = .1f, float far = 500) =>
        new(viewport, eye, target, Vector3.UnitY,
            Matrix4x4.CreateOrthographic(height * viewport.Width / viewport.Height, height, near, far));

    public bool Project(Vector3 world, out UiVector2 screen)
    {
        var clip = Vector4.Transform(new Vector4(world, 1), ViewProjection);
        if (clip.W <= 0) { screen = default; return false; }
        var p = clip / clip.W;
        screen = new(Viewport.X + (1 + p.X) * .5f * Viewport.Width, Viewport.Y + (1 - p.Y) * .5f * Viewport.Height);
        return p.X is >= -1 and <= 1 && p.Y is >= -1 and <= 1 && p.Z is >= 0 and <= 1;
    }

    public Ray3D Ray(UiVector2 screen)
    {
        var xy = new Vector2(2 * (screen.X - Viewport.X) / Viewport.Width - 1, 1 - 2 * (screen.Y - Viewport.Y) / Viewport.Height);
        var a = Vector4.Transform(new Vector4(xy, 0, 1), Inverse);
        var b = Vector4.Transform(new Vector4(xy, 1, 1), Inverse);
        var start = new Vector3(a.X, a.Y, a.Z) / a.W;
        var delta = new Vector3(b.X, b.Y, b.Z) - start * b.W;
        return new(start, Vector3.Normalize(delta));
    }

    /// <summary>Conservative local AABB against the six clip planes, including nonuniformly scaled models.</summary>
    public bool Visible(Vector3 minimum, Vector3 maximum, in Matrix4x4 world)
        => Visible(minimum, maximum, world, ViewProjection);

    internal static bool Visible(Vector3 minimum, Vector3 maximum, in Matrix4x4 world, in Matrix4x4 viewProjection)
    {
        var m = world * viewProjection;
        var x = new Vector4(m.M11, m.M21, m.M31, m.M41);
        var y = new Vector4(m.M12, m.M22, m.M32, m.M42);
        var z = new Vector4(m.M13, m.M23, m.M33, m.M43);
        var w = new Vector4(m.M14, m.M24, m.M34, m.M44);
        var center = new Vector4((minimum + maximum) * .5f, 1);
        var radius = new Vector4((maximum - minimum) * .5f, 0);
        return Inside(w + x) && Inside(w - x) && Inside(w + y) && Inside(w - y) && Inside(z) && Inside(w - z);

        bool Inside(Vector4 plane) =>
            Vector4.Dot(plane, center) + Vector4.Dot(Vector4.Abs(plane), radius) >= -1e-5f;
    }
}
