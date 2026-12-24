using System.Numerics;
using Duxel.Core;

namespace Duxel.Game.Content;

internal sealed partial class FilmLighting
{
    private readonly Vector3 _environment;
    private readonly Vector3[] _hemisphere;

    private static Vector3[] Hemisphere(int samples)
    {
        var directions = new Vector3[samples * Variants];
        for (int j = 0; j < Variants; j++)
        for (int i = 0; i < samples; i++)
        {
            float z2 = (i + ((j * 149 & 255) + .5f) / Variants) / samples;
            float r = MathF.Sqrt(1 - z2);
            var (sin, cos) = MathF.SinCos(2.39996323f * i + 2 * MathF.PI * (j + .5f) / Variants);
            directions[j * samples + i] = new(r * cos, r * sin, MathF.Sqrt(z2));
        }
        return directions;
    }

    // Cosine-weighted hemisphere sampling cancels the Lambertian cosine/pi term.
    // A miss sees the actual environment. A hit sees emission and one direct-light estimate.
    private Vector3 Indirect(in Sample hit)
    {
        int variant = hit.Variant;
        int samples = _hemisphere.Length / Variants;
        float epsilon = .000003f * Math.Max(1, hit.Position.Length());
        Vector3 origin = hit.Position + hit.Face * epsilon;
        var n = hit.Normal;
        var axis = MathF.Abs(n.Y) < .95f ? Vector3.UnitY : Vector3.UnitX;
        var tangent = Vector3.Normalize(Vector3.Cross(axis, n));
        var bitangent = Vector3.Cross(n, tangent);
        Vector3 sum = default;
        for (int i = 0; i < samples; i++)
        {
            var s = _hemisphere[variant * samples + i];
            var direction = tangent * s.X + bitangent * s.Y + n * s.Z;
            if (Vector3.Dot(hit.Face, direction) <= 0) continue;
            var ray = new Ray3D(origin, direction);
            if (!_rays!.Intersect(ray, epsilon, float.PositiveInfinity, out var contact, _alpha))
            {
                sum += _environment;
                continue;
            }
            ref readonly var surface = ref _surfaces[contact.Part];
            sum += surface.Emission;
            var pigment = Pigment(contact, out var uv);
            if (surface.Shader == UiMeshShader.Unlit)
            {
                if (surface.Emission == Vector3.Zero)
                    sum += UiSrgb.ToLinear(new(pigment.X, pigment.Y, pigment.Z));
                continue;
            }
            var color = UiSrgb.ToLinear(new(pigment.X, pigment.Y, pigment.Z)) *
                (1 - surface.Metallic * SurfaceFactors(surface, uv).Y);
            var at = ray.At(contact.Distance);
            var normal = Vector3.Dot(contact.Normal, direction) < 0 ? contact.Normal : -contact.Normal;
            Vector3 light = default;
            for (int k = 0; k < _lights.Length; k++)
            {
                ref readonly var lamp = ref _lights[k];
                float factor = 1, distance = float.PositiveInfinity;
                var l = -lamp.Forward;
                if (!lamp.Sun)
                {
                    int id = (variant * 173 + i * 149 + k * 57) & (Variants - 1);
                    var position = lamp.Samples == 0 ? lamp.Position :
                        _emitters[lamp.First + id * lamp.Samples + (i + variant + k) % lamp.Samples];
                    l = position - at;
                    float d2 = Math.Max(1e-9f, l.LengthSquared());
                    distance = MathF.Sqrt(d2);
                    l /= distance;
                    float cosine = lamp.Forward == Vector3.Zero ? 1 : -Vector3.Dot(lamp.Forward, l);
                    if (cosine <= 0) continue;
                    factor = cosine / d2;
                }
                float nl = Vector3.Dot(normal, l);
                if (nl <= 0) continue;
                light += lamp.Radiance * (factor * nl * Visibility(at, normal, l, distance));
            }
            sum += color * light;
        }
        return sum / samples;
    }
}
