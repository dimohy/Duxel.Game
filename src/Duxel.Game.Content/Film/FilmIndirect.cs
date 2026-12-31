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

    private readonly int _bounces;
    private readonly bool _glossy;

    // Cosine-weighted sampling cancels the Lambertian cosine/pi term.
    private Vector3 Indirect(in Sample hit, Vector3 eye, in Reflectance material, in Lobe lobe, float rough, Vector3 diffuse)
    {
        int samples = _hemisphere.Length / Variants;
        var n = hit.Normal;
        var axis = MathF.Abs(n.Y) < .95f ? Vector3.UnitY : Vector3.UnitX;
        var tangent = Vector3.Normalize(Vector3.Cross(axis, n));
        var bitangent = Vector3.Cross(n, tangent);
        Vector3 sum = default, specular = default;
        if (_glossy) diffuse *= Vector3.One - material.Fresnel(Vector3.Dot(eye, n));
        for (int i = 0; i < samples; i++)
        {
            var s = _hemisphere[hit.Variant * samples + i];
            var direction = tangent * s.X + bitangent * s.Y + n * s.Z;
            if (Vector3.Dot(hit.Face, direction) > 0)
                sum += Incoming(hit, direction, i);
            if (!_glossy) continue;

            // Sample the visible GGX normals by stretching the view, sampling a spherical
            // cap around it and unstretching the half vector (Dupuy & Benyoub, 2023).
            float nv = Vector3.Dot(n, eye);
            if (nv <= 0) continue;
            float a = rough * rough;
            Vector3 view = Vector3.Normalize((eye - n * nv) * a + n * nv + lobe.StretchVector(eye, a));
            float z = 1 - (1 + Vector3.Dot(view, n)) * s.Z * s.Z;
            float scale = MathF.Sqrt(Math.Max(0, 1 - z * z) / Math.Max(1e-10f, s.X * s.X + s.Y * s.Y));
            Vector3 half = view + n * z + (bitangent * s.X - tangent * s.Y) * scale;
            half = Vector3.Normalize(half * a + n * ((1 - a) * Vector3.Dot(n, half)) + lobe.StretchVector(half, a));
            float vh = Vector3.Dot(eye, half);
            Vector3 reflected = half * (2 * vh) - eye;
            float nl = Vector3.Dot(n, reflected);
            if (nl <= 0 || Vector3.Dot(hit.Face, reflected) <= 0) continue;
            // The VNDF density cancels D and G1(view), leaving Fresnel * G2 / G1(view).
            float v = lobe.Mask(eye, nv, a);
            float l = lobe.Mask(reflected, nl, a);
            float weight = nl * (nv + v) / (nl * v + nv * l);
            specular += material.Fresnel(vh) * weight * Incoming(hit, reflected, i);
        }
        return diffuse * (sum / samples) + specular / samples;
    }

    private Vector3 Incoming(in Sample hit, Vector3 direction, int i)
    {
        int variant = hit.Variant;
        int samples = _hemisphere.Length / Variants;
        Vector3 point = hit.Position, face = hit.Face, throughput = Vector3.One, sum = default;
        for (int depth = 0; depth < _bounces; depth++)
        {
            float epsilon = .000003f * Math.Max(1, point.Length());
            var ray = new Ray3D(point + face * epsilon, direction);
            if (!_rays!.Intersect(ray, epsilon, float.PositiveInfinity, out var contact, _alpha))
                return sum + throughput * _environment;
            ref readonly var surface = ref _surfaces[contact.Part];
            sum += throughput * surface.Emission;
            var pigment = Pigment(contact, out var uv);
            var color = UiSrgb.ToLinear(new(pigment.X, pigment.Y, pigment.Z));
            if (surface.Shader == UiMeshShader.Unlit)
                return surface.Emission == Vector3.Zero ? sum + throughput * color : sum;
            throughput *= color * (1 - surface.Metallic * SurfaceFactors(surface, uv).Y);
            point = ray.At(contact.Distance);
            face = Vector3.Dot(contact.Normal, direction) < 0 ? contact.Normal : -contact.Normal;
            sum += throughput * BounceLight(point, face, variant, i);
            if (depth + 1 >= _bounces) break;
            variant = (variant * 73 + i * 157 + depth * 31 + 101) & (Variants - 1);
            var s = _hemisphere[variant * samples + (i + variant) % samples];
            var axis = MathF.Abs(face.Y) < .95f ? Vector3.UnitY : Vector3.UnitX;
            var tangent = Vector3.Normalize(Vector3.Cross(axis, face));
            direction = tangent * s.X + Vector3.Cross(face, tangent) * s.Y + face * s.Z;
        }
        return sum;
    }

    private Vector3 BounceLight(Vector3 at, Vector3 normal, int variant, int i)
    {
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
        return light;
    }
}
