using System.Numerics;

namespace Duxel.Game.PathTracing;

/// <summary>What a surface in a <see cref="PathTracer"/> is made of. Colors are linear light, not sRGB.</summary>
/// <param name="Color">The share of red, green and blue light that comes back. For a metal the color of its reflections, for glass the
/// color that light takes on when it crosses the surface twice.</param>
/// <param name="Roughness">0 is polished, 1 is as dull as chalk.</param>
/// <param name="Metallic">1 is bare metal, 0 is everything else.</param>
public record struct PathMaterial(Vector3 Color, float Roughness = .5f, float Metallic = 0)
{
    /// <summary>Light that the surface sends out itself. 1 is as bright as a white surface in full light.</summary>
    public Vector3 Emission { get; set; }

    /// <summary>1 lets light through like glass, 0 lets none through. The mesh must be closed.</summary>
    public float Transmission { get; set; }

    /// <summary>How strongly light bends inside. Water has 1.33, glass 1.5, diamond 2.42. It also sets how much a surface that is not
    /// metal reflects.</summary>
    public float Ior { get; set; } = 1.5f;

    /// <summary>The strength of the clear reflection on a surface that is not metal. 1 is what <see cref="Ior"/> gives, 0 is none.</summary>
    public float Specular { get; set; } = 1;

    /// <summary>A layer of clear varnish over the material, from 0 to 1.</summary>
    public float Coat { get; set; }

    public float CoatRoughness { get; set; } = .03f;

    /// <summary>Shade the sharp edges of the mesh as if they were rounded with this radius, in units of the scene. The outline stays as it
    /// is. A line where two surfaces pass through each other is not an edge of the mesh.</summary>
    public float Edge { get; set; }

    /// <summary>Bumps: how fast the surface rises along each axis of the mesh. Set it in <see cref="PathTracer.Surface"/>, for example
    /// with <see cref="SurfaceNoise.Rise"/>. Only the shading changes.</summary>
    public Vector3 Bump { get; set; }

    /// <summary>A direction in the scene to shade the surface with, on either side of it. Set it in <see cref="PathTracer.Surface"/>. Zero keeps the
    /// direction of the mesh.</summary>
    public Vector3 Normal { get; set; }

    /// <summary>The direction of the varnish. Zero lets it follow the bumps and <see cref="Normal"/>. Use <see cref="PathPoint.Mesh"/> for smooth
    /// varnish over a bumpy material.</summary>
    public Vector3 CoatNormal { get; set; }

    /// <summary>Any number. It tells the materials apart in <see cref="PathTracer.Surface"/>.</summary>
    public int Kind { get; set; }

    internal readonly bool IsValid => Finite(Color) && Finite(Emission) && float.IsFinite(Roughness + Metallic + Transmission + Specular + Coat + CoatRoughness)
        && Ior is >= 1 and < 10 && Edge >= 0 && float.IsFinite(Edge);

    private static bool Finite(Vector3 v) => float.IsFinite(v.LengthSquared()) && v.X >= 0 && v.Y >= 0 && v.Z >= 0;
}

/// <summary>The place where a path meets a surface.</summary>
/// <param name="Part">The number that <see cref="PathTracer.Add"/> returned.</param>
/// <param name="Position">In the scene.</param>
/// <param name="Local">In the mesh, before it was placed in the scene. A pattern that uses it moves with the object.</param>
/// <param name="Normal">The direction of the surface on the side of the viewer. Rounded edges are included.</param>
/// <param name="Mesh">The direction without rounded edges.</param>
/// <param name="Direction">From the viewer to the surface.</param>
/// <param name="UV">The texture coordinates of the mesh.</param>
/// <param name="Color">The vertex color of the mesh as linear light. The color of the material is multiplied with it already.</param>
public readonly record struct PathPoint(int Part, Vector3 Position, Vector3 Local, Vector3 Normal, Vector3 Mesh, Vector3 Direction, Vector2 UV, Vector3 Color);

/// <summary>A flat lamp that shines to one side, such as a softbox. Reflections show it. The camera does not.</summary>
/// <param name="Target">Any point that the lamp faces.</param>
/// <param name="Color">Linear light.</param>
/// <param name="Watts">The light it sends out in total. A larger lamp of the same power is softer and less bright.</param>
public sealed record PathLight(Vector3 Position, Vector3 Target, float Width, float Height, Vector3 Color, float Watts)
{
    /// <summary>The lamp is an ellipse instead of a rectangle.</summary>
    public bool IsRound { get; init; }

    /// <summary>The direction that Height follows, as far as the target allows.</summary>
    public Vector3 Up { get; init; } = Vector3.UnitY;

    internal PathLamp Place()
    {
        var forward = Vector3.Normalize(Target - Position);
        var right = Vector3.Cross(forward, Up);
        if (right.LengthSquared() < 1e-8f) right = Vector3.Cross(forward, MathF.Abs(forward.X) < .9f ? Vector3.UnitX : Vector3.UnitZ);
        right = Vector3.Normalize(right);
        float area = Width * Height * (IsRound ? MathF.PI / 4 : 1);
        var radiance = Color * (Watts / (MathF.PI * area));
        if (!(Width > 0 && Height > 0) || !float.IsFinite(radiance.LengthSquared() + forward.LengthSquared() + Position.LengthSquared()) ||
            radiance.X < 0 || radiance.Y < 0 || radiance.Z < 0)
            throw new ArgumentException("A lamp needs a size, a target and a finite power.");
        return new()
        {
            Center = Position, Forward = forward, Right = right, Up = Vector3.Cross(right, forward), Width = Width, Height = Height, Area = area,
            Round = IsRound ? 1 : 0, Radiance = radiance, Reach = MathF.Sqrt(Width * Width + Height * Height) / 2,
            Power = area * (.2126f * radiance.X + .7152f * radiance.Y + .0722f * radiance.Z)
        };
    }
}

/// <summary>Where the picture is taken from.</summary>
/// <param name="Slope">Half the height of the picture at distance 1.</param>
/// <param name="Aperture">The radius of the lens opening in units of the scene. Zero keeps everything sharp.</param>
/// <param name="Focus">The distance that is sharp, measured along the view direction.</param>
public readonly record struct PathCamera(Vector3 Eye, Vector3 Right, Vector3 Up, Vector3 Forward, float Slope, float Aperture = 0, float Focus = 1)
{
    /// <summary>Look at a point. The angle is the height of the picture.</summary>
    public static PathCamera Look(Vector3 eye, Vector3 target, float fovRadians, Vector3? up = null)
    {
        var forward = Vector3.Normalize(target - eye);
        var right = Vector3.Normalize(Vector3.Cross(forward, up ?? Vector3.UnitY));
        float slope = MathF.Tan(fovRadians / 2);
        if (!float.IsFinite(right.LengthSquared() + eye.LengthSquared()) || !(slope > 0) || !float.IsFinite(slope))
            throw new ArgumentException("The camera needs a target, an upright direction and an angle below 180 degrees.");
        return new(eye, right, Vector3.Cross(right, forward), forward, slope, 0, Vector3.Distance(eye, target));
    }

    /// <summary>Look at a point through a lens as on a real camera.</summary>
    /// <param name="millimeters">The focal length. 50 looks natural, 85 suits portraits, 24 is wide.</param>
    /// <param name="fStop">The size of the opening. 2 blurs the background, 16 keeps nearly everything sharp. Zero blurs nothing.</param>
    /// <param name="focus">The point that is sharp. Without it the target is.</param>
    /// <param name="sensor">Height of the picture on the sensor in millimeters.</param>
    /// <param name="meter">The length of one meter in units of the scene. It decides how strong the blur is.</param>
    public static PathCamera Lens(Vector3 eye, Vector3 target, float millimeters, float fStop = 0, Vector3? focus = null, Vector3? up = null,
        float sensor = 24, float meter = 1)
    {
        var camera = Look(eye, target, 2 * MathF.Atan(sensor / (2 * millimeters)), up);
        float distance = Vector3.Dot((focus ?? target) - eye, camera.Forward);
        if (!(distance > 0)) throw new ArgumentException("The point in focus lies behind the camera.");
        return camera with { Aperture = fStop > 0 ? millimeters * .001f * meter / (2 * fStop) : 0, Focus = distance };
    }

    /// <summary>The place of a point in a picture of this size, in pixels from the top left. False behind the camera.</summary>
    public bool Project(Vector3 point, int width, int height, out Vector2 pixel)
    {
        var to = point - Eye;
        float depth = Vector3.Dot(to, Forward);
        pixel = default;
        if (depth <= 0) return false;
        float scale = height / (2 * Slope * depth);
        pixel = new(width * .5f + Vector3.Dot(to, Right) * scale, height * .5f - Vector3.Dot(to, Up) * scale);
        return true;
    }
}
