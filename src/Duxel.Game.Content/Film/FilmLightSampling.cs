using System.Numerics;

namespace Duxel.Game.Content;

internal sealed partial class FilmLighting
{
    private const int Variants = 256;

    private static Vector3[] Samples(in Light light, int count)
    {
        if (count == 0 || light.Sun || light.Radius == 0 || light.Forward == Vector3.Zero) return [];
        var axis = MathF.Abs(light.Forward.Y) < .95f ? Vector3.UnitY : Vector3.UnitX;
        var tangent = Vector3.Normalize(Vector3.Cross(axis, light.Forward));
        var bitangent = Vector3.Cross(light.Forward, tangent);
        var result = new Vector3[count * Variants];
        // Interleave low-discrepancy disc sets in screen space. A stationary pose produces identical pixels.
        for (int j = 0; j < Variants; j++)
        for (int i = 0; i < count; ++i)
        {
            var (sin, cos) = MathF.SinCos(2.39996323f * i + 2 * MathF.PI * (j + .5f) / Variants);
            float phase = ((j * 149 & 255) + .5f) / Variants;
            float length = MathF.Sqrt((i + phase) / count) * light.Radius;
            result[j * count + i] = light.Position + length * (cos * tangent + sin * bitangent);
        }
        return result;
    }

    // Average over the emitting disc. Do not blur a central reflection by inflating material roughness.
    // Correlated Smith masking and GGX share the same squared-roughness parameter.
    private Vector3 Integrate(in Sample hit, Vector3 eye, float nv, in Reflectance reflectance, in Lobe lobe, float roughness, in Light light)
    {
        Vector3 n = hit.Normal;
        float a = roughness * roughness, a2 = a * a;
        float vMask = lobe.Mask(eye, nv, a);
        Vector3 sum = default;
        int first = light.First + hit.Variant * light.Samples;
        for (int i = 0; i < light.Samples; i++)
        {
            Vector3 l = _emitters[first + i] - hit.Position;
            float d2 = Math.Max(l.LengthSquared(), 1e-9f);
            float distance = MathF.Sqrt(d2);
            l /= distance;
            float nl = Vector3.Dot(n, l);
            float cos = -Vector3.Dot(light.Forward, l);
            if (nl <= 0 || cos <= 0) continue;
            float visible = _rays == null ? 1 : Visibility(hit.Position, hit.Face, l, distance);
            if (visible <= 0) continue;
            Vector3 h = eye + l;
            h /= Math.Max(1e-6f, h.Length());
            float nh = Math.Clamp(Vector3.Dot(n, h), 0, 1);
            float vh = Math.Clamp(Vector3.Dot(eye, h), 0, 1);
            float den = 1 + nh * nh * (a2 - 1);
            float distribution = lobe.Stretch > 0 ? lobe.Distribution(h, n, nh, a) : a2 / (den * den);
            float masking = .5f / (nl * vMask + nv * lobe.Mask(l, nl, a));
            var direct = reflectance.Direct(nv, nl, nh, vh, distribution * masking);
            sum += direct * (nl * cos * visible / d2);
        }
        return light.Radiance * sum / light.Samples;
    }
}