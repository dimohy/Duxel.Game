using System.Numerics;
using System.Runtime.InteropServices;
using Duxel.Core;

namespace Duxel.Game.Content;

/// <summary>Stationary lamps in the glTF world (metres, Y up). Color is linear RGB.
/// Forward points from an area or sun lamp into the scene. Size is the disc diameter.</summary>
public sealed record FilmLight(string Kind, float[] Position, float[] Forward, float[] Color, float Energy, float Size);

/// <summary>Scene-linear lighting. The default preview uses up to four shadow maps.
/// TraceShadows tests the live geometry against all lights.</summary>
public sealed record FilmLightRig(FilmLight[] Lamps, float Exposure = 0, float Bounce = .16f, float FilterWidth = .48f, int AreaSamples = 0)
{
    /// <summary>Test the deformed triangles between each surface sample and each lamp. A graphics adapter does this work when
    /// there is one. See <see cref="Gpu.Mode"/>.</summary>
    public bool TraceShadows { get; init; }
    /// <summary>Cosine-weighted diffuse paths per subpixel. Zero uses the approximate Bounce term.</summary>
    public int IndirectSamples { get; init; }
    /// <summary>Maximum traced segments per indirect path, including the first ray leaving the visible surface.</summary>
    public int IndirectBounces { get; init; } = 1;
    /// <summary>Also trace a GGX reflection at the visible surface for each indirect sample.</summary>
    public bool GlossyReflections { get; init; }
    /// <summary>Use standard sRGB output without the preview highlight shoulder. An embedded view transform takes precedence.</summary>
    public bool StandardSrgb { get; init; }
    /// <summary>Optional direct-light diffusion by glTF material name. Requires traced shadows.</summary>
    public FilmSubsurface[]? Subsurface { get; init; }
    /// <summary>Constant environment radiance, in linear RGB. Only used by indirect rays.</summary>
    public float[]? Environment { get; init; }
    /// <summary>Resolve scene radiance before grading. Choose box, gaussian (sigma) or blackmanHarris (radius).
    /// Leave null for the legacy display-referred resolve.</summary>
    public string? PixelFilter { get; init; }
    /// <summary>Use the host's Open Image Denoise 2 CPU device on the resolved linear frame.</summary>
    public bool Denoise { get; init; }
}

/// <summary>Diffuse with a finite source, GGX highlights and a soft highlight roll-off.
/// Indirect illumination samples the environment and the live scene.</summary>
internal sealed partial class FilmLighting
{
    /// <summary>First and Samples tell which emitter points a pixel tests. No samples stand for a single point.</summary>
    private readonly record struct Light(Vector3 Position, Vector3 Forward, Vector3 Radiance, float Radius, bool Sun, int First, int Samples);
    private readonly Light[] _lights;
    private readonly GpuArray<Vector3> _emitters;
    private readonly float _exposure;
    private readonly float _bounce;
    private FilmLightShadow[] _maps = [];
    private float _strength;

    private readonly FilmViewTransform? _display;
    private readonly GltfModel _model;
    private readonly bool _trace;
    private readonly bool _standardSrgb;
    internal bool NeedsDepthPass => _rays != null;

    public FilmLighting(FilmLightRig rig, GltfModel model)
    {
        _model = model;
        _trace = rig.TraceShadows;
        _standardSrgb = rig.StandardSrgb;
        _bounces = rig.IndirectBounces;
        _glossy = rig.GlossyReflections;
        if (_bounces is < 1 or > 4 || (rig.IndirectSamples == 0 && (_bounces > 1 || _glossy)))
            throw new InvalidDataException("Use 1–4 indirect bounces. Extra bounces and glossy reflections need indirect samples.");
        _display = model.ViewTransform;
        _filter = rig.PixelFilter switch
        {
            null when rig.FilterWidth == 0 || rig.FilterWidth is >= .25f and <= 1 => null,
            "box" => UiPixelFilter.Box,
            "gaussian" when rig.FilterWidth is >= .25f and <= 1 => UiPixelFilter.Gaussian,
            "blackmanHarris" when rig.FilterWidth is >= .5f and <= 4 => UiPixelFilter.BlackmanHarris,
            _ => throw new InvalidDataException("Use box, gaussian (sigma .25–1), or blackmanHarris (radius .5–4).")
        };
        _width = rig.FilterWidth;
        if (rig.Denoise && _filter == null)
            throw new InvalidDataException("Denoising requires scene-linear reconstruction. Set pixelFilter.");
        if (rig.Denoise) _denoiser = FilmDenoiser.Cpu;
        if (rig.Lamps is not { Length: >= 1 and <= 16 } || rig.Exposure is not (>= -10 and <= 10) ||
            rig.Bounce is not (>= 0 and <= 4))
            throw new InvalidDataException("Supply 1–16 lamps, exposure between -10 and 10, and bounce between 0 and 4.");
        if (rig.AreaSamples is < 0 or > 256) throw new InvalidDataException("Use 0 to 256 light samples.");
        if (rig.IndirectSamples is < 0 or > 32 || rig.IndirectSamples > 0 && !_trace)
            throw new InvalidDataException("Use 0 to 32 indirect samples. Enable traced shadows to sample indirect light.");
        _environment = rig.Environment is { } sky ? Read(sky) : Vector3.Zero;
        if (Vector3.Min(_environment, Vector3.Zero) != Vector3.Zero)
            throw new InvalidDataException("Environment radiance cannot be negative.");
        _hemisphere = Hemisphere(rig.IndirectSamples);
        _lights = new Light[rig.Lamps.Length];
        var emitters = new List<Vector3>();
        _exposure = MathF.Pow(2, rig.Exposure);
        _bounce = rig.Bounce;
        for (int i = 0; i < _lights.Length; i++)
        {
            var lamp = rig.Lamps[i];
            if (lamp == null || lamp.Kind is not ("AREA" or "POINT" or "SUN") ||
                lamp.Energy is not (>= 0 and <= 1e10f) || lamp.Size is not (>= 0 and <= 1e6f))
                throw new InvalidDataException($"Check kind, energy and size of lamp {i}.");
            var color = Read(lamp.Color);
            var direction = Read(lamp.Forward);
            if (Vector3.Min(color, Vector3.Zero) != Vector3.Zero || lamp.Kind != "POINT" && direction.LengthSquared() < 1e-10f)
                throw new InvalidDataException($"Check direction and color of lamp {i}.");
            float divisor = lamp.Kind switch { "AREA" => MathF.PI, "POINT" => 4 * MathF.PI, _ => 1f };
            var light = new Light(Read(lamp.Position), lamp.Kind == "POINT" ? Vector3.Zero : Vector3.Normalize(direction),
                color * (lamp.Energy / (MathF.PI * divisor)), lamp.Size * .5f, lamp.Kind == "SUN", emitters.Count, 0);
            var points = Samples(light, rig.AreaSamples);
            emitters.AddRange(points);
            _lights[i] = light with { Samples = points.Length / Variants };
        }
        _emitters = new(CollectionsMarshal.AsSpan(emitters));
        var profiles = DiffusionProfiles(rig, model, out _diffusion);
        _surfaces = Surfaces(model, profiles, out int tangents);
        _tangents = tangents == 0 ? [] : new Vector4[tangents];
        if (tangents > 0 && RasterTriangle == null) _legacyParts = new MeshRayScene?[model.Parts.Length];
        _pictures = Pictures(model);
        _shade = ShadeSample;

        static Vector3 Read(float[] v) => v is { Length: 3 } &&
            v.All(x => x is >= -1e6f and <= 1e6f) ? new(v[0], v[1], v[2])
            : throw new InvalidDataException("Expected three finite coordinates for a light.");
    }

    public void PrepareShadows(Vector3 center, float extent, float strength)
    {
        _strength = strength;
        if (_trace)
        {
            _rays = new MeshRayScene();
            _corners = Corners(_model);
            return;
        }
        _maps = _lights.Take(4).Select(lamp => new FilmLightShadow(lamp.Position, lamp.Forward,
            lamp.Sun, lamp.Radius, center, extent)).ToArray();
    }

    public void DrawShadows(GltfPose pose, ReadOnlySpan<UiTextureId> textures, Func<UiTextureId, UiImageData> pixels)
    {
        if (_rays != null || _tangents.Length > 0) UpdateTriangles(pose);
        foreach (var map in _maps) map.Draw(pose, textures, pixels);
    }

    public Vector3 Key(Vector3 center)
    {
        var first = _lights[0];
        if (first.Sun || first.Forward != Vector3.Zero) return -first.Forward;
        Vector3 d = first.Position - center;
        return d.LengthSquared() < 1e-10f ? Vector3.UnitY : Vector3.Normalize(d);
    }

    public Vector4 Shade(in UiMeshFragment hit, in UiMeshInstance instance, in UiMeshView view)
    {
        int pixel = hit.Y * _stride + hit.X;
        if (_denoiser != null)
        {
            _normalSamples![pixel] = hit.Normal;
            _albedoSamples![pixel] = UiSrgb.ToLinear(new(hit.BaseColor.X, hit.BaseColor.Y, hit.BaseColor.Z));
        }
        if (instance.Shader != UiMeshShader.Lit)
        {
            if (_records) _newest[pixel] = 0;
            var emission = _surfaces[hit.SurfaceIndex].Emission;
            if (instance.Shader == UiMeshShader.Unlit && emission != Vector3.Zero) return Output(pixel, emission);
            if (_radiance != null) _radiance[pixel] = UiSrgb.ToLinear(new(hit.Color.X, hit.Color.Y, hit.Color.Z));
            return hit.Color;
        }
        var point = new Sample
        {
            Position = hit.Position, Surface = hit.SurfaceIndex, Normal = hit.Normal, Face = hit.FaceNormal, UV = hit.UV,
            Variant = (hit.X * 193 + hit.Y * 146) & (Variants - 1), Color = new(hit.BaseColor.X, hit.BaseColor.Y, hit.BaseColor.Z)
        };
        var tangent = _tangents.Length == 0 ? default : Tangent(hit);
        if (!_records) return Output(pixel, Illuminate(point, view.Eye, tangent));
        Record(point, pixel, tangent);
        return Vector4.UnitW;
    }

    /// <summary>The light that leaves a visible point towards the eye. The CPU and loops on the graphics adapter share this method
    /// and everything it calls.</summary>
    private Vector3 Illuminate(in Sample hit, Vector3 origin, Vector4 tangent)
    {
        ref readonly var surface = ref _surfaces[hit.Surface];
        var albedo = UiSrgb.ToLinear(hit.Color);
        Vector3 n = hit.Normal, eye = origin - hit.Position;
        eye /= Math.Max(eye.Length(), 1e-8f);
        float nv = Math.Max(.001f, Vector3.Dot(n, eye));
        var factors = SurfaceFactors(surface, hit.UV);
        float metallic = surface.Metallic * factors.Y;
        var reflectance = new Reflectance(surface, albedo, metallic, nv);
        var ambient = Vector3.Lerp(new(1.05f, .73f, .6f), new(.61f, .81f, 1.23f), n.Y * .5f + .5f);
        float rough = Math.Max(.07f, surface.Roughness * factors.X);
        var lobe = Anisotropy(hit, surface, rough, tangent);
        if (lobe.ConvertedRoughness > 0) rough = lobe.ConvertedRoughness;
        var rgb = _hemisphere.Length > 0
            ? Indirect(hit, eye, reflectance, lobe, rough, albedo * (1 - metallic))
            : albedo * ambient * _bounce;
        for (int i = 0; i < _lights.Length; i++)
        {
            ref readonly var source = ref _lights[i];
            if (source.Samples > 0)
            {
                var center = Vector3.Normalize(source.Position - hit.Position);
                rgb += Integrate(hit, eye, nv, reflectance, lobe, rough, source) * MapVisibility(i, hit, center);
                continue;
            }
            Vector3 l = -source.Forward;
            float factor = 1, radius = 0;
            if (!source.Sun)
            {
                l = source.Position - hit.Position;
                float dist2 = MathF.Max(.000001f, l.LengthSquared());
                l /= MathF.Sqrt(dist2);
                float cosine = source.Forward == Vector3.Zero ? 1 : -Vector3.Dot(source.Forward, l);
                if (cosine <= 0) continue;
                factor = cosine / (dist2 + source.Radius * source.Radius);
                radius = Math.Min(1, source.Radius / MathF.Sqrt(dist2));
            }
            float nl = Vector3.Dot(n, l);
            if (nl < -radius) continue;
            float smooth = nl >= radius ? nl : (nl + radius) * (nl + radius) / Math.Max(.0001f, 4 * radius);
            Vector3 h = eye + l;
            h /= Math.Max(.0001f, h.Length());
            float nh = Math.Max(0, Vector3.Dot(n, h));
            float vh = Math.Clamp(Vector3.Dot(eye, h), 0, 1);
            float a = Math.Min(1, rough * rough + radius * .52f);
            float den = 1 + nh * nh * (a * a - 1);
            float distribution = a * a / Math.Max(1e-8f, den * den);
            if (lobe.Stretch > 0) distribution = lobe.Distribution(h, n, nh, a);
            float k = (rough + 1) * (rough + 1) * .125f;
            float masking = .25f / ((nv * (1 - k) + k) * (smooth * (1 - k) + k));
            if (lobe.Stretch > 0)
                masking = .5f / Math.Max(1e-7f, smooth * lobe.Mask(eye, nv, a) + nv * lobe.Mask(l, smooth, a));
            var direct = reflectance.Direct(nv, smooth, nh, vh, distribution * masking);
            float visible = _rays == null ? MapVisibility(i, hit, l) : Visibility(hit.Position, hit.Face, l,
                source.Sun ? float.PositiveInfinity : (source.Position - hit.Position).Length());
            float weight = factor * smooth * visible;
            rgb += source.Radiance * direct * weight;
        }
        if (surface.Scatter.Count > 0)
            rgb += reflectance.Scattered * DiffuseTransport(hit, surface.Scatter);
        return rgb + surface.Emission;
    }

    /// <summary>What the shadow map of a lamp lets through. Traced light has no maps, and loops on the adapter are always traced.</summary>
    private float MapVisibility(int lamp, in Sample hit, Vector3 l)
    {
        if (Gpu.IsRunning || lamp >= _maps.Length) return 1;
        return 1 - _strength * (1 - _maps[lamp].Visibility(hit.Position, hit.Normal, Vector3.Dot(hit.Normal, l)));
    }

    private Vector4 Output(int pixel, Vector3 rgb)
    {
        if (_radiance == null) return new(Display(rgb), 1);
        _radiance[pixel] = rgb;
        return Vector4.UnitW;
    }

    private Vector3 Display(Vector3 rgb)
    {
        rgb *= _exposure;
        if (_display != null) return _display.Display(rgb);
        if (_standardSrgb) return UiSrgb.ToDisplay(Vector3.Clamp(rgb, Vector3.Zero, Vector3.One));
        // Keep dark pigments linear and compress highlights as they approach white.
        var shoulder = Vector3.Max(Vector3.Zero, rgb - new Vector3(.4f));
        rgb = Vector3.Min(rgb, new Vector3(.4f)) + shoulder / (Vector3.One + shoulder * (1 / .6f));
        return UiSrgb.ToDisplay(rgb);
    }
}
