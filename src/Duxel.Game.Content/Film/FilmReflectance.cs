using System.Numerics;
using System.Runtime.CompilerServices;

namespace Duxel.Game.Content;

internal sealed partial class FilmLighting
{
    // glTF KHR_materials_specular and KHR_materials_sheen. Shared by the disc integrator and the preview path.
    private readonly struct Reflectance
    {
        private readonly Vector3 _pigment, _f0, _f90, _velvet;
        private readonly float _normalReflectance, _grazing, _sheenExponent, _baseWeight;

        public Reflectance(in GltfModel.Part part, Vector3 color, float metallic, float nv)
        {
            float r = (part.Ior - 1) / (part.Ior + 1);
            var dielectric = Vector3.Min(Vector3.One, part.SpecularColor * (r * r)) * part.SpecularFactor;
            _pigment = color * (1 - metallic);
            _f0 = Vector3.Lerp(dielectric, color, metallic);
            _f90 = new(part.SpecularFactor + metallic * (1 - part.SpecularFactor));
            _normalReflectance = MaxRgb(dielectric);
            _grazing = part.SpecularFactor - _normalReflectance;
            if (part.SheenColor == Vector3.Zero)
            {
                _baseWeight = 1;
                return;
            }
            _sheenExponent = .5f / Math.Max(.001f, part.SheenRoughness * part.SheenRoughness);
            _velvet = part.SheenColor * (1 + _sheenExponent);
            _baseWeight = 1 - MaxRgb(part.SheenColor) * SheenEnergy.Lookup(nv, part.SheenRoughness);
        }

        private static float MaxRgb(Vector3 v) => Math.Max(v.X, Math.Max(v.Y, v.Z));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector3 Direct(float nv, float nl, float nh, float vh, float ggx)
        {
            float edge = 1 - vh, square = edge * edge;
            float f = square * square * edge;
            var baseLayer = _pigment * (1 - _normalReflectance - _grazing * f) + Vector3.Lerp(_f0, _f90, f) * ggx;
            if (_sheenExponent == 0) return baseLayer;
            // Charlie distribution times pi, with Ashikhmin–Premoze visibility.
            float velvet = MathF.Pow(Math.Max(0, 1 - nh * nh), _sheenExponent) * Visibility(nv, nl);
            return baseLayer * _baseWeight + _velvet * velvet;
        }

        private static float Visibility(float nv, float nl) => .25f / Math.Max(1e-6f, nv + nl - nv * nl);

        // Directional albedo of a white sheen layer. Integrate the very same visibility
        // function used for shading, instead of assuming a constant light loss.
        private static class SheenEnergy
        {
            private const int Steps = 32;
            private static readonly float[,] Values = Integrate();

            internal static float Lookup(float view, float roughness)
            {
                float x = Math.Clamp(view, 0, 1) * Steps;
                float y = Math.Clamp(roughness, 0, 1) * Steps;
                int i = Math.Min(Steps - 1, (int)x);
                int j = Math.Min(Steps - 1, (int)y);
                return float.Lerp(float.Lerp(Values[i, j], Values[i + 1, j], x - i),
                    float.Lerp(Values[i, j + 1], Values[i + 1, j + 1], x - i), y - j);
            }

            private static float[,] Integrate()
            {
                const int height = 32, angles = 32;
                var table = new float[Steps + 1, Steps + 1];
                for (int i = 0; i <= Steps; i++)
                {
                    float nv = (float)i / Steps;
                    for (int k = 0; k < height; k++)
                    {
                        float nl = (k + .5f) / height;
                        float scale = 2 * nl * Visibility(nv, nl) / (height * angles);
                        float radius = MathF.Sqrt((1 - nv * nv) * (1 - nl * nl));
                        for (int a = 0; a < angles; a++)
                        {
                            float vl = nv * nl + radius * MathF.Cos(MathF.PI * (a + .5f) / angles);
                            float sineSquared = Math.Max(0, 1 - (nv + nl) * (nv + nl) / (2 + 2 * vl));
                            for (int j = 0; j <= Steps; j++)
                            {
                                float rough = (float)j / Steps;
                                float power = .5f / Math.Max(.001f, rough * rough);
                                table[i, j] += scale * (1 + power) * MathF.Pow(sineSquared, power);
                            }
                        }
                    }
                }
                return table;
            }
        }
    }
}
