using System.Numerics;

namespace Duxel.Game.PathTracing;

/// <summary>How one place on a surface scatters light. All directions are relative to the normal, which is Z, and point away from the
/// surface. The layers are varnish, then metal, glass, or a clear reflection over a dull base.</summary>
/// <remarks>Rough surfaces use the GGX distribution. Light that would bounce several times between its facets is added as in Christopher
/// Kulla and Alejandro Conty, "Revisiting Physically Based Shading at Imageworks" (2017).</remarks>
internal struct PathScattering
{
    /// <summary>Smaller values would lose the reflection to rounding.</summary>
    private const float Sharpest = 2e-4f;

    private Vector3 _dull, _metal, _metalBoost, _tint, _view;
    // The varnish may have another direction. These are its axes, and the view along them.
    private Vector3 _coatRight, _coatUp, _coatNormal, _coatView;
    /// <summary>The direction of the mesh. The varnish sends light to its side, also when that is below a bump.</summary>
    private Vector3 _face;
    private float _alpha, _coatAlpha, _ior, _eta, _coatBoost, _clearBoost, _glassBoost, _viewMask, _coatMask;
    private float _coat, _metallic, _glass, _clear, _specular;
    private float _pickCoat, _pickMetal, _pickGlass, _pickClear, _pickDull;

    /// <summary>The share of light that comes back or passes, by color. The denoiser uses it.</summary>
    public Vector3 Albedo;
    /// <summary>The share of the light that keeps a clear direction.</summary>
    public float Sharpness;

    /// <param name="view">To the viewer. Z is positive.</param>
    /// <param name="coat">The normal of the varnish, also relative to the surface.</param>
    /// <param name="face">The direction of the mesh, also relative to the surface.</param>
    /// <param name="inside">The path is inside the glass.</param>
    /// <param name="blur">The least roughness, squared.</param>
    /// <param name="reflects">False leaves out everything but the dull base.</param>
    public PathScattering(in PathMaterial material, Vector3 view, Vector3 coat, Vector3 face, bool inside, float blur, bool reflects, GpuArray<float> tables)
    {
        _view = view;
        var color = Vector3.Clamp(material.Color, Vector3.Zero, Vector3.One);
        float roughness = Math.Clamp(material.Roughness, 0f, 1f), coatRoughness = Math.Clamp(material.CoatRoughness, 0f, 1f);
        _alpha = MathF.Max(MathF.Max(Sharpest, blur), roughness * roughness);
        _coatAlpha = MathF.Max(MathF.Max(Sharpest, blur), coatRoughness * coatRoughness);
        roughness = MathF.Sqrt(_alpha);
        coatRoughness = MathF.Sqrt(_coatAlpha);
        _viewMask = Mask(view.Z, _alpha);
        _ior = material.Ior;
        _eta = inside ? 1 / _ior : _ior;

        float rest = 1;
        if (reflects && material.Coat > 0)
        {
            _coat = MathF.Min(1, material.Coat);
            _coatNormal = coat;
            _face = face;
            Basis(coat, out _coatRight, out _coatUp);
            _coatView = new(Vector3.Dot(view, _coatRight), Vector3.Dot(view, _coatUp), MathF.Max(1e-4f, Vector3.Dot(view, coat)));
            _coatMask = Mask(_coatView.Z, _coatAlpha);
            float back = _coat * PathTables.Clear(tables, coatRoughness, _coatView.Z, 1.5f, out _coatBoost);
            _pickCoat = back;
            rest = 1 - back;
        }
        float metallic = Math.Clamp(material.Metallic, 0f, 1f), glass = Math.Clamp(material.Transmission, 0f, 1f);
        _metallic = reflects ? rest * metallic : 0;
        rest *= 1 - metallic;
        _glass = reflects ? rest * glass : 0;
        rest *= 1 - glass;
        Vector3 metalBack = Vector3.Zero;
        if (_metallic > 0)
        {
            _metal = color;
            _metalBoost = PathTables.Boost(tables, roughness, view.Z, color + (Vector3.One - color) * (1f / 21), out _);
            metalBack = color + (Vector3.One - color) * Fifth(view.Z);
            _pickMetal = _metallic * Mean(metalBack);
        }
        if (_glass > 0)
        {
            _glassBoost = 1 / PathTables.Glass(tables, roughness, view.Z, _ior, inside);
            _tint = Vector3.SquareRoot(color);
            _pickGlass = _glass;
        }
        _specular = Math.Clamp(material.Specular, 0f, 1f);
        if (reflects && _specular > 0 && _ior > 1)
        {
            _clear = rest;
            float back = _specular * PathTables.Clear(tables, roughness, view.Z, _ior, out _clearBoost);
            _clearBoost *= _specular;
            _pickClear = rest * back;
            rest *= MathF.Max(0, 1 - back);
        }
        _dull = color * rest;
        _pickDull = Mean(_dull);

        // Every layer that gives light back needs a chance, also when it is dark.
        float sum = _pickCoat + _pickMetal + _pickGlass + _pickClear + _pickDull;
        Albedo = new Vector3(_pickCoat + _pickClear) + metalBack * _metallic + _tint * _glass + _dull;
        float limit = .27f * .27f;
        Sharpness = sum <= 0 ? 0 : ((_coatAlpha < limit ? _pickCoat : 0) + (_alpha < limit ? _pickMetal + _pickGlass + _pickClear : 0)) / sum;
        float scale = sum > 0 ? 1 / sum : 0;
        _pickCoat *= scale;
        _pickMetal *= scale;
        _pickGlass *= scale;
        _pickClear *= scale;
        _pickDull *= scale;
        if (sum <= 0) _pickDull = 1;
    }

    /// <summary>Light can only leave on the side of the viewer.</summary>
    public readonly bool IsOpaque => _glass <= 0;
    public readonly bool HasCoat => _coat > 0;

    /// <summary>Tom Duff and others, "Building an Orthonormal Basis, Revisited" (2017).</summary>
    public static void Basis(Vector3 n, out Vector3 right, out Vector3 up)
    {
        float sign = n.Z >= 0 ? 1 : -1, a = -1 / (sign + n.Z), b = n.X * n.Y * a;
        right = new(1 + sign * n.X * n.X * a, sign * b, -sign * n.X);
        up = new(b, sign + n.Y * n.Y * a, -n.Y);
    }

    private static float Mean(Vector3 v) => (v.X + v.Y + v.Z) * (1f / 3);
    private static float Fifth(float cosine)
    {
        float c = Math.Clamp(1 - cosine, 0f, 1f), s = c * c;
        return s * s * c;
    }

    /// <summary>The share that a clear surface reflects, after Fresnel. Eta is the inner index over the outer one.</summary>
    public static float Fresnel(float cosine, float eta)
    {
        float g = eta * eta - 1 + cosine * cosine;
        if (g <= 0) return 1;
        g = MathF.Sqrt(g);
        float a = (g - cosine) / (g + cosine), b = (cosine * (g + cosine) - 1) / (cosine * (g - cosine) + 1);
        return .5f * a * a * (1 + b * b);
    }

    /// <summary>Smith's Lambda.</summary>
    private static float Mask(float cosine, float alpha)
    {
        float square = MathF.Max(1e-12f, cosine * cosine);
        return .5f * (MathF.Sqrt(1 + alpha * alpha * MathF.Max(0, 1 - square) / square) - 1);
    }

    /// <summary>The GGX distribution. X and Y of the facet stay exact on very smooth surfaces, where Z is nearly 1.</summary>
    private static float Facets(Vector3 half, float alpha)
    {
        float x = half.X / alpha, y = half.Y / alpha, q = x * x + y * y + half.Z * half.Z;
        return 1 / (MathF.PI * alpha * alpha * q * q);
    }

    /// <summary>Choose a facet that reflects the view above the surface in most cases. Kenta Eto and Yusuke Tokuyoshi, "Bounded VNDF
    /// Sampling for Smith–GGX Reflections" (2023).</summary>
    internal static Vector3 ReflectingFacet(Vector3 view, float alpha, Vector2 random)
    {
        var stretched = Vector3.Normalize(new Vector3(alpha * view.X, alpha * view.Y, view.Z));
        float turn = 2 * MathF.PI * random.X, lowest = Bound(view, alpha) * stretched.Z;
        float z = (1 - random.Y) * (1 + lowest) - lowest, r = MathF.Sqrt(Math.Clamp(1 - z * z, 0f, 1f));
        var half = new Vector3(r * MathF.Cos(turn), r * MathF.Sin(turn), z) + stretched;
        return Vector3.Normalize(new Vector3(alpha * half.X, alpha * half.Y, MathF.Max(1e-7f, half.Z)));
    }

    private static float Bound(Vector3 view, float alpha)
    {
        float s = 1 + MathF.Sqrt(view.X * view.X + view.Y * view.Y), a = alpha * alpha;
        s *= s;
        return (1 - a) * s / (s + a * view.Z * view.Z);
    }

    /// <summary>The density of ReflectingFacet per solid angle of the reflected ray.</summary>
    internal static float ReflectingDensity(Vector3 view, Vector3 half, float alpha)
    {
        float t = MathF.Sqrt(alpha * alpha * (view.X * view.X + view.Y * view.Y) + view.Z * view.Z);
        return Facets(half, alpha) / (2 * (Bound(view, alpha) * view.Z + t));
    }

    /// <summary>Choose any facet that the viewer sees. Eric Heitz, "Sampling the GGX Distribution of Visible Normals" (2018), in the form
    /// by Jonathan Dupuy and Anis Benyoub (2023).</summary>
    internal static Vector3 VisibleFacet(Vector3 view, float alpha, Vector2 random)
    {
        var stretched = Vector3.Normalize(new Vector3(alpha * view.X, alpha * view.Y, view.Z));
        float turn = 2 * MathF.PI * random.X, z = (1 - random.Y) * (1 + stretched.Z) - stretched.Z, r = MathF.Sqrt(Math.Clamp(1 - z * z, 0f, 1f));
        var half = new Vector3(r * MathF.Cos(turn), r * MathF.Sin(turn), z) + stretched;
        return Vector3.Normalize(new Vector3(alpha * half.X, alpha * half.Y, MathF.Max(1e-7f, half.Z)));
    }

    /// <summary>Reflected light per light, with the cosine, and without color.</summary>
    internal static float Mirror(Vector3 view, Vector3 light, Vector3 half, float alpha) =>
        Facets(half, alpha) / (4 * view.Z * (1 + Mask(view.Z, alpha) + Mask(light.Z, alpha)));

    /// <summary>The share of light that leaves glass at the first bounce, reflected or not, for one visible facet.</summary>
    internal static float Kept(Vector3 view, Vector3 half, float alpha, float eta)
    {
        float cosine = Vector3.Dot(view, half), back = Fresnel(cosine, eta), seen = 1 + Mask(view.Z, alpha);
        float mirrored = (2 * cosine * half - view).Z, sum = mirrored > 0 ? back * seen / (seen + Mask(mirrored, alpha)) : 0;
        if (back >= 1) return sum;
        float r = 1 / eta, passed = (half * (r * cosine - MathF.Sqrt(MathF.Max(0, 1 - r * r * (1 - cosine * cosine)))) - view * r).Z;
        return passed < 0 ? sum + (1 - back) * seen / (seen + Mask(-passed, alpha)) : sum;
    }

    /// <summary>The share of light from one direction that leaves to the viewer, with the cosine, and the density of Choose for that direction.</summary>
    public readonly Vector3 Evaluate(Vector3 light, out float density)
    {
        density = 0;
        if (light.Z <= 0)
        {
            if (_coat > 0 && Vector3.Dot(light, _face) > 0) return Varnish(light, out density);
            if (_glass <= 0 || light.Z == 0) return Vector3.Zero;
            var across = _view + light * _eta;
            float length = across.Length();
            if (length < 1e-6f) return Vector3.Zero;
            across /= across.Z < 0 ? -length : length;
            return Through(light, across, out density);
        }
        var half = Vector3.Normalize(_view + light);
        float cosine = Math.Clamp(Vector3.Dot(_view, half), 0f, 1f);
        var sum = _dull * (light.Z * (1 / MathF.PI));
        density = _pickDull * light.Z * (1 / MathF.PI);
        if (_metallic > 0 || _clear > 0 || _glass > 0)
        {
            float facets = Facets(half, _alpha), mirror = facets / (4 * _view.Z * (1 + _viewMask + Mask(light.Z, _alpha)));
            if (_metallic > 0 || _clear > 0) density += (_pickMetal + _pickClear) * ReflectingDensity(_view, half, _alpha);
            if (_metallic > 0) sum += _metalBoost * (_metal + (Vector3.One - _metal) * Fifth(cosine)) * (_metallic * mirror);
            if (_clear > 0) sum += new Vector3(_clear * _clearBoost * Fresnel(cosine, _ior) * mirror);
            if (_glass > 0)
            {
                float back = Fresnel(cosine, _eta);
                sum += new Vector3(_glass * _glassBoost * back * mirror);
                density += _pickGlass * back * facets / (4 * _view.Z * (1 + _viewMask));
            }
        }
        if (_coat > 0)
        {
            sum += Varnish(light, out float other);
            density += other;
        }
        return sum;
    }

    private readonly Vector3 Varnish(Vector3 light, out float density)
    {
        density = 0;
        var across = new Vector3(Vector3.Dot(light, _coatRight), Vector3.Dot(light, _coatUp), Vector3.Dot(light, _coatNormal));
        if (across.Z <= 0) return Vector3.Zero;
        var half = Vector3.Normalize(_coatView + across);
        density = _pickCoat * ReflectingDensity(_coatView, half, _coatAlpha);
        return new(_coat * _coatBoost * Fresnel(Math.Clamp(Vector3.Dot(_coatView, half), 0f, 1f), 1.5f) * Facets(half, _coatAlpha) /
            (4 * _coatView.Z * (1 + _coatMask + Mask(across.Z, _coatAlpha))));
    }

    /// <summary>Refraction at a facet, after Bruce Walter and others, "Microfacet Models for Refraction through Rough Surfaces" (2007).</summary>
    private readonly Vector3 Through(Vector3 light, Vector3 half, out float density)
    {
        density = 0;
        float toView = Vector3.Dot(_view, half), toLight = Vector3.Dot(light, half);
        if (toView <= 0 || toLight >= 0) return Vector3.Zero;
        float bend = toView + _eta * toLight;
        float common = (1 - Fresnel(toView, _eta)) * Facets(half, _alpha) * toView * -toLight * _eta * _eta / (MathF.Max(1e-12f, bend * bend) * _view.Z);
        density = _pickGlass * common / (1 + _viewMask);
        return _tint * (_glass * _glassBoost * common / (1 + _viewMask + Mask(-light.Z, _alpha)));
    }

    /// <summary>Choose where the path goes on.</summary>
    /// <param name="weight">Evaluate over density.</param>
    /// <param name="dull">The dull base sent it.</param>
    /// <returns>False if the light is lost.</returns>
    public readonly bool Choose(float layer, Vector2 random, out Vector3 light, out Vector3 weight, out float density, out bool dull)
    {
        dull = false;
        bool varnish = false;
        weight = Vector3.Zero;
        density = 0;
        if (layer < _pickGlass)
        {
            var half = VisibleFacet(_view, _alpha, random);
            float cosine = Vector3.Dot(_view, half), back = Fresnel(cosine, _eta);
            if (layer / _pickGlass < back) light = 2 * cosine * half - _view;
            else
            {
                float r = 1 / _eta, inner = MathF.Sqrt(MathF.Max(0, 1 - r * r * (1 - cosine * cosine)));
                light = half * (r * cosine - inner) - _view * r;
                if (light.Z >= 0 || _coat > 0 && Vector3.Dot(light, _face) > 0) return false;
                var passed = Through(light, half, out density);
                if (!(density > 0)) return false;
                weight = passed / density;
                return true;
            }
        }
        else if (layer < _pickGlass + _pickMetal + _pickClear)
        {
            var half = ReflectingFacet(_view, _alpha, random);
            light = 2 * Vector3.Dot(_view, half) * half - _view;
        }
        else if (layer < _pickGlass + _pickMetal + _pickClear + _pickCoat)
        {
            var half = ReflectingFacet(_coatView, _coatAlpha, random);
            half = 2 * Vector3.Dot(_coatView, half) * half - _coatView;
            light = _coatRight * half.X + _coatUp * half.Y + _coatNormal * half.Z;
            varnish = true;
        }
        else
        {
            float r = MathF.Sqrt(random.X), turn = 2 * MathF.PI * random.Y;
            light = new(r * MathF.Cos(turn), r * MathF.Sin(turn), MathF.Sqrt(MathF.Max(0, 1 - random.X)));
            dull = true;
        }
        if (light.Z <= 0 && !(varnish && Vector3.Dot(light, _face) > 0)) return false;
        var share = Evaluate(light, out density);
        if (!(density > 0)) return false;
        weight = share / density;
        return true;
    }
}
