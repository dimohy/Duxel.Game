using System.Numerics;
using System.Runtime.InteropServices;
using Duxel.Core;

namespace Duxel.Game.Content;

/// <summary>Redistribute part of the direct diffuse light over a surface. Distance is the positive
/// RGB scale of the normalized diffusion profile in metres, not a blur radius in pixels.</summary>
public sealed record FilmSubsurface(string Material, float[] Distance, float Weight = 1, int Samples = 8);

internal sealed partial class FilmLighting
{
    private readonly record struct Diffusion(int First, int Count, float Weight);
    private readonly record struct Probe(Vector2 Offset, Vector3 Weight);
    private readonly GpuArray<Probe> _diffusion;

    private static Dictionary<string, Diffusion> DiffusionProfiles(FilmLightRig rig, GltfModel model, out GpuArray<Probe> samples)
    {
        var result = new Dictionary<string, Diffusion>(StringComparer.Ordinal);
        var probes = new List<Probe>();
        if (rig.Subsurface is { Length: > 0 } && !rig.TraceShadows)
            throw new InvalidDataException("Subsurface diffusion needs traced shadows.");
        foreach (var profile in rig.Subsurface ?? [])
        {
            if (profile == null || string.IsNullOrWhiteSpace(profile.Material) || profile.Weight is not (> 0 and <= 1) ||
                profile.Distance is not { Length: 3 } d || d.Any(x => x is not (>= .000001f and <= 1)) ||
                profile.Samples is < 3 or > 32)
                throw new InvalidDataException("Supply a material, three diffusion distances in [0.000001,1] metres, weight in (0,1] and 3-32 samples.");
            bool found = false;
            foreach (ref readonly var part in model.Parts)
                if (part.MaterialName == profile.Material && part.Material.Shader == UiMeshShader.Lit) found = true;
            if (!found || !result.TryAdd(profile.Material, new(probes.Count, profile.Samples, profile.Weight)))
                throw new InvalidDataException($"Specify each lit subsurface material once. Check '{profile.Material}'.");
            AddProfile(probes, d, profile.Samples);
        }
        samples = new(CollectionsMarshal.AsSpan(probes));
        return result;
    }

    // Christensen & Burley normalized diffusion. Sample a shared mixture of the RGB radial
    // densities. Invert the stratified CDF once per profile, not in the pixel loop.
    private static void AddProfile(List<Probe> probes, float[] d, int count)
    {
        static double Tail(double r, double scale) => .25 * Math.Exp(-r / scale) + .75 * Math.Exp(-r / (3 * scale));
        static double Pdf(double r, double scale) => (Math.Exp(-r / scale) + Math.Exp(-r / (3 * scale))) / (4 * scale);
        var radii = new float[count];
        var weights = new Vector3[count];
        var sum = Vector3.Zero;
        for (int i = 0; i < count; i++)
        {
            double low = 0, high = 24 * d.Max();
            double p = 1 - (i + .5) / count;
            for (int j = 0; j < 40; j++)
            {
                double mid = (low + high) * .5;
                if (Tail(mid, d[0]) + Tail(mid, d[1]) + Tail(mid, d[2]) > p * 3) low = mid;
                else high = mid;
            }
            radii[i] = (float)high;
            var density = new Vector3((float)Pdf(high, d[0]), (float)Pdf(high, d[1]), (float)Pdf(high, d[2]));
            weights[i] = density / (density.X + density.Y + density.Z);
            sum += weights[i];
        }
        for (int v = 0; v < Variants; v++)
        for (int i = 0; i < count; i++)
        {
            var (sin, cos) = MathF.SinCos(2.39996323f * i + 2 * MathF.PI * (v + .5f) / Variants);
            probes.Add(new(new Vector2(cos, sin) * radii[i], weights[i] / sum));
        }
    }

    // Probe the live mesh in world space. Keep the local light for missed samples,
    // back faces and different parts. A silhouette must not pull in the background.
    private Vector3 DiffuseTransport(in Sample hit, in Diffusion profile)
    {
        var n = hit.Normal;
        var axis = MathF.Abs(n.Y) < .95f ? Vector3.UnitY : Vector3.UnitX;
        var tangent = Vector3.Normalize(Vector3.Cross(axis, n));
        var bitangent = Vector3.Cross(n, tangent);
        float epsilon = .000006f * Math.Max(1, hit.Position.Length());
        int start = profile.First + hit.Variant * profile.Count;
        Vector3 sum = default;
        for (int i = 0; i < profile.Count; i++)
        {
            var sample = _diffusion[start + i];
            var offset = sample.Offset;
            float height = offset.Length() + epsilon;
            var origin = hit.Position + tangent * offset.X + bitangent * offset.Y + n * height;
            var ray = new Ray3D(origin, -n);
            var position = hit.Position;
            var normal = hit.Face;
            if (_rays!.Intersect(ray, 0, 2 * height, out var entry, _alpha) && entry.Part == hit.Surface &&
                Vector3.Dot(entry.Normal, n) > .25f)
            {
                position = ray.At(entry.Distance);
                normal = entry.Normal;
            }
            sum += sample.Weight * BounceLight(position, normal, hit.Variant, i);
        }
        return sum;
    }
}
