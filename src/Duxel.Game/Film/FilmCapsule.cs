using System.Numerics;
using static System.MathF;

namespace Duxel.Game;

/// <summary>A segment with a radius in world units. Place capsules along posed limbs to fit a
/// procedural garment to an animated skeleton without depending on the order of the frames.</summary>
public readonly struct FilmCapsule
{
    public Vector3 A { get; }
    public Vector3 B { get; }
    public float Radius { get; }

    public FilmCapsule(Vector3 a, Vector3 b, float radius)
    {
        if (!float.IsFinite(a.LengthSquared()) || !float.IsFinite(b.LengthSquared()))
            throw new ArgumentException("Use finite capsule endpoints.");
        if (!(radius > 0 && float.IsFinite(radius))) throw new ArgumentOutOfRangeException(nameof(radius));
        A = a;
        B = b;
        Radius = radius;
    }

    /// <summary>Push a point on a horizontal clothing ring out along its XZ normal.
    /// A tangent to each capsule bounds the fabric even between two leg bones.
    /// Blend is the width in world units over which folds gradually yield to contact.
    /// Only the supplied vertices are constrained. Allow extra clearance for trim and interpolation.</summary>
    public static Vector3 Drape(Vector3 point, Vector2 outward, ReadOnlySpan<FilmCapsule> limbs, float blend = .025f)
    {
        if (!float.IsFinite(point.LengthSquared())) throw new ArgumentOutOfRangeException(nameof(point));
        if (!(blend >= 0 && float.IsFinite(blend))) throw new ArgumentOutOfRangeException(nameof(blend));
        var length = outward.Length();
        if (!(length > 0 && float.IsFinite(length))) throw new ArgumentOutOfRangeException(nameof(outward));
        var n = new Vector3(outward.X, 0, outward.Y) / length;
        float offset = 0;
        foreach (ref readonly var limb in limbs)
        {
            if (limb.Radius <= 0) throw new ArgumentException("Use initialized capsules.", nameof(limbs));
            var a = limb.A - point;
            var b = limb.B - point;
            float da = Vector3.Dot(a, n), db = Vector3.Dot(b, n);

            // In the radial/vertical plane a supporting line of slope m must clear both
            // end circles by r measured perpendicular to the line. Use the tightest bound
            // at the sample's height, including the common tangent along an inclined bone.
            float r = limb.Radius;
            float Tangent(float m) => Max(da - m * a.Y, db - m * b.Y) + r * Sqrt(1 + m * m);
            float limit = Min(Max(da, db) + r, Min(Tangent(-1.65f), Tangent(1.65f)));
            float dy = b.Y - a.Y;
            if (Abs(dy) > 1e-6f)
                limit = Min(limit, Tangent(Math.Clamp((db - da) / dy, -1.65f, 1.65f)));
            float overlap = Max(0, blend - Abs(offset - limit));
            offset = Max(offset, limit) + (blend > 0 ? overlap * overlap / (4 * blend) : 0);
        }
        return point + n * offset;
    }
}
