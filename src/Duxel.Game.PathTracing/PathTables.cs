using System.Numerics;

namespace Duxel.Game.PathTracing;

/// <summary>How much light rough surfaces give back in total. The values are integrated once per program.</summary>
internal static class PathTables
{
    private const int Fine = 32, Coarse = 16, Means = Fine * Fine, ClearFrom = Means + Fine, Cube = Coarse * Coarse * Coarse;
    private const int EnterFrom = ClearFrom + Cube, LeaveFrom = EnterFrom + Cube, RoundFrom = LeaveFrom + Cube, Rounds = 65;
    /// <summary>The last row stands for a refractive index of 9.5.</summary>
    private const float Densest = .9f;
    private static readonly Lazy<float[]> Numbers = new(Integrate);

    public static ReadOnlySpan<float> Values => Numbers.Value;

    private static float At(GpuArray<float> table, int first, int size, float x, float y)
    {
        x = Math.Clamp(x, 0f, 1f) * (size - 1);
        y = Math.Clamp(y, 0f, 1f) * (size - 1);
        int i = Math.Min((int)x, size - 2), j = Math.Min((int)y, size - 2);
        float a = x - i, b = y - j;
        int at = first + j * size + i;
        return (table[at] * (1 - a) + table[at + 1] * a) * (1 - b) + (table[at + size] * (1 - a) + table[at + size + 1] * a) * b;
    }

    private static float At(GpuArray<float> table, int first, float roughness, float cosine, float ior)
    {
        float root = MathF.Sqrt(MathF.Max(0, (ior - 1) / (ior + 1)));
        float z = Math.Clamp(root / Densest, 0f, 1f) * (Coarse - 1);
        int k = Math.Min((int)z, Coarse - 2);
        float c = z - k;
        return At(table, first + k * Coarse * Coarse, Coarse, roughness, Bend(cosine)) * (1 - c) +
            At(table, first + (k + 1) * Coarse * Coarse, Coarse, roughness, Bend(cosine)) * c;
    }

    /// <summary>Rows lie closer together where the view grazes the surface.</summary>
    private static float Bend(float cosine) => MathF.Sqrt(Math.Clamp(cosine, 0f, 1f));

    /// <summary>The factor that adds light from several bounces between facets. Mean is the color of one bounce over all directions.</summary>
    /// <param name="once">The share of light that leaves after one bounce.</param>
    public static Vector3 Boost(GpuArray<float> table, float roughness, float cosine, Vector3 mean, out float once)
    {
        once = At(table, 0, Fine, roughness, Bend(cosine));
        float x = Math.Clamp(roughness, 0f, 1f) * (Fine - 1);
        int i = Math.Min((int)x, Fine - 2);
        float all = table[Means + i] * (1 - (x - i)) + table[Means + i + 1] * (x - i);
        var more = mean * all / (Vector3.One - mean * (1 - all));
        return Vector3.One + more * ((1 - once) / once);
    }

    /// <summary>The share that a clear layer reflects, with all bounces, and the factor for them.</summary>
    public static float Clear(GpuArray<float> table, float roughness, float cosine, float ior, out float boost)
    {
        // The mean of Fresnel's reflection over all directions is a fit by Kulla and Conty.
        boost = Boost(table, roughness, cosine, new Vector3((ior - 1) / (4.08567f + 1.00071f * ior)), out float once).X;
        float straight = (ior - 1) / (ior + 1);
        straight *= straight;
        return (straight + (1 - straight) * At(table, ClearFrom, roughness, cosine, ior)) * once * boost;
    }

    /// <summary>The share that glass reflects and lets through at the first bounce.</summary>
    public static float Glass(GpuArray<float> table, float roughness, float cosine, float ior, bool inside) =>
        MathF.Max(.05f, At(table, inside ? LeaveFrom : EnterFrom, roughness, cosine, ior));

    /// <summary>A distance from 0 to 1 whose density falls with the cube of the rest, for round edges.</summary>
    public static float Round(GpuArray<float> table, float random)
    {
        float x = MathF.Sqrt(Math.Clamp(random, 0f, 1f)) * (Rounds - 1);
        int i = Math.Min((int)x, Rounds - 2);
        return table[RoundFrom + i] * (1 - (x - i)) + table[RoundFrom + i + 1] * (x - i);
    }

    private static Vector3 View(int row, int rows)
    {
        float root = MathF.Max(.02f, row / (float)(rows - 1)), z = MathF.Min(root * root, .99999f);
        return new(MathF.Sqrt(1 - z * z), 0, z);
    }

    private static float Alpha(int column, int columns)
    {
        float roughness = column / (float)(columns - 1);
        return MathF.Max(2e-4f, roughness * roughness);
    }

    private static float[] Integrate()
    {
        const int samples = 1024, rough = 512;
        var values = new float[RoundFrom + Rounds];
        Parallel.For(0, Fine, j =>
        {
            for (int i = 0; i < Fine; i++)
            {
                var view = View(j, Fine);
                float alpha = Alpha(i, Fine), sum = 0;
                for (uint s = 0; s < samples; s++)
                {
                    var half = PathScattering.ReflectingFacet(view, alpha, new PathRandom(s, 1).Pair());
                    var light = 2 * Vector3.Dot(view, half) * half - view;
                    if (light.Z > 0) sum += PathScattering.Mirror(view, light, half, alpha) / PathScattering.ReflectingDensity(view, half, alpha);
                }
                values[j * Fine + i] = Math.Clamp(sum / samples, 1e-3f, 1);
            }
        });
        for (int i = 0; i < Fine; i++)
        {
            // The rows are even steps of the root r of the cosine c, so 2 c dc is 4 r³ dr.
            double sum = 0, weight = 0;
            for (int j = 0; j < Fine; j++)
            {
                double r = j / (Fine - 1.0), w = r * r * r * (j == Fine - 1 ? .5 : 1);
                sum += w * values[j * Fine + i];
                weight += w;
            }
            values[Means + i] = (float)(sum / weight);
        }
        Parallel.For(0, Coarse * Coarse, row =>
        {
            int k = row / Coarse, j = row % Coarse;
            float root = Densest * MathF.Max(.02f, k / (float)(Coarse - 1)), f = root * root, ior = (1 + f) / (1 - f), base0 = f * f;
            var view = View(j, Coarse);
            for (int i = 0; i < Coarse; i++)
            {
                float alpha = Alpha(i, Coarse), clear = 0, plain = 0, enter = 0, leave = 0;
                for (uint s = 0; s < rough; s++)
                {
                    var random = new PathRandom(s, 2).Pair();
                    var half = PathScattering.ReflectingFacet(view, alpha, random);
                    float cosine = Vector3.Dot(view, half);
                    var light = 2 * cosine * half - view;
                    if (light.Z > 0)
                    {
                        float share = PathScattering.Mirror(view, light, half, alpha) / PathScattering.ReflectingDensity(view, half, alpha);
                        plain += share;
                        clear += share * (PathScattering.Fresnel(cosine, ior) - base0) / (1 - base0);
                    }
                    half = PathScattering.VisibleFacet(view, alpha, random);
                    enter += PathScattering.Kept(view, half, alpha, ior);
                    leave += PathScattering.Kept(view, half, alpha, 1 / ior);
                }
                int at = row * Coarse + i;
                values[ClearFrom + at] = plain > 0 ? Math.Clamp(clear / plain, 0, 1) : 0;
                values[EnterFrom + at] = enter / rough;
                values[LeaveFrom + at] = leave / rough;
            }
        });
        for (int i = 0; i < Rounds; i++)
        {
            // The share of all points nearer than x is 10x² - 20x³ + 15x⁴ - 4x⁵.
            double low = 0, high = 1, root = i / (Rounds - 1.0), share = root * root;
            for (int step = 0; step < 40; step++)
            {
                double x = (low + high) / 2, square = x * x;
                if (square * (10 - 20 * x + 15 * square - 4 * square * x) < share) low = x;
                else high = x;
            }
            values[RoundFrom + i] = (float)high;
        }
        return values;
    }
}
