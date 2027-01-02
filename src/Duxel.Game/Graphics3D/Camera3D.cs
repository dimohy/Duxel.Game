using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics.Arm;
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
        ViewProjection = MatrixProduct.Multiply(Matrix4x4.CreateLookAt(eye, target, up), projection);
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
        => new ClipReach(minimum, maximum, MatrixProduct.Multiply(world, viewProjection)).Visible;
}

/// <summary>How far a box reaches into the visible side of the clip planes. A negative reach puts all of it outside.</summary>
internal readonly struct ClipReach
{
    /// <summary>The planes at the left, right, bottom and top.</summary>
    public readonly Vector4 Sides;
    /// <summary>The planes at the front and back.</summary>
    public readonly Vector4 Ends;
    /// <summary>Smallest clip depth of the box.</summary>
    public readonly float Nearest;

    public ClipReach(Vector3 minimum, Vector3 maximum, in Matrix4x4 clip)
    {
        var center = Vector4.Transform((minimum + maximum) * .5f, clip);
        var radius = (maximum - minimum) * .5f;
        var x = new Vector4(clip.M11, clip.M12, clip.M13, clip.M14);
        var y = new Vector4(clip.M21, clip.M22, clip.M23, clip.M24);
        var z = new Vector4(clip.M31, clip.M32, clip.M33, clip.M34);
        Sides = SidePlanes(center) + Vector4.Abs(SidePlanes(x)) * radius.X + Vector4.Abs(SidePlanes(y)) * radius.Y
            + Vector4.Abs(SidePlanes(z)) * radius.Z;
        Ends = EndPlanes(center) + Vector4.Abs(EndPlanes(x)) * radius.X + Vector4.Abs(EndPlanes(y)) * radius.Y
            + Vector4.Abs(EndPlanes(z)) * radius.Z;
        Nearest = 2 * center.Z - Ends.X;
    }

    public bool Visible => Inside(new(1e-5f), new(1e-5f));

    /// <summary>Whether the box comes within the given distances of the visible side of every plane.</summary>
    public bool Inside(Vector4 sides, Vector4 ends) =>
        Vector4.GreaterThanOrEqualAll(Sides, -sides) && Vector4.GreaterThanOrEqualAll(Ends, -ends);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector4 SidePlanes(Vector4 clip) => new Vector4(clip.W) + (AdvSimd.Arm64.IsSupported
        ? Vector4.Shuffle(clip, 0, 0, 1, 1) * new Vector4(1, -1, 1, -1)
        : new Vector4(clip.X, -clip.X, clip.Y, -clip.Y));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector4 EndPlanes(Vector4 clip) => new(clip.Z, clip.W - clip.Z, clip.Z, clip.W - clip.Z);
}
