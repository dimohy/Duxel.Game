using System.Numerics;
using Duxel.Core;

namespace Duxel.Game.Content;

/// <summary>Stationary lamps in the glTF world (metres, Y up). Color is linear RGB.
/// Forward points from an area or sun lamp into the scene. Size is the disc diameter.</summary>
public sealed record FilmLight(string Kind, float[] Position, float[] Forward, float[] Color, float Energy, float Size);

/// <summary>Scene-linear lighting. The default preview uses up to four shadow maps.
/// TraceShadows tests the live geometry against all lights.</summary>
public sealed record FilmLightRig(FilmLight[] Lamps, float Exposure = 0, float Bounce = .16f, float FilterWidth = .48f, int AreaSamples = 0)
{
    /// <summary>Test the deformed triangles between each surface sample and each lamp.</summary>
    public bool TraceShadows { get; init; }
    /// <summary>Cosine-weighted paths for one diffuse bounce per subpixel. Zero uses the approximate Bounce term.</summary>
    public int IndirectSamples { get; init; }
    /// <summary>Constant environment radiance, in linear RGB. Only used by indirect rays.</summary>
    public float[]? Environment { get; init; }
    /// <summary>Resolve scene radiance before grading. Choose box, gaussian (sigma) or blackmanHarris (radius).
    /// Leave null for the legacy display-referred resolve.</summary>
    public string? PixelFilter { get; init; }
    /// <summary>Use the host's Open Image Denoise 2 CPU device on the resolved linear frame.</summary>
    public bool Denoise { get; init; }
}

/// <summary>Diffuse with a finite source, GGX highlights and a soft highlight roll-off.
/// Indirect illumination supports one diffuse interaction with live geometry.</summary>
internal sealed partial class FilmLighting
{
    private readonly record struct Light(Vector3 Position, Vector3 Forward, Vector3 Radiance, float Radius, bool Sun);
    private readonly Light[] _lights;
    private readonly Vector3[][] _emitters;
    private readonly float _exposure;
    private readonly float _bounce;
    private FilmLightShadow[] _maps = [];
    private float _strength;

    private readonly FilmViewTransform? _display;
    private readonly GltfModel _model;
    private readonly bool _trace;
    internal bool NeedsDepthPass => _rays != null;

    public FilmLighting(FilmLightRig rig, GltfModel model)
    {
        _model = model;
        _trace = rig.TraceShadows;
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
        _emitters = new Vector3[_lights.Length][];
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
            _lights[i] = new(Read(lamp.Position), lamp.Kind == "POINT" ? Vector3.Zero : Vector3.Normalize(direction),
                color * (lamp.Energy / (MathF.PI * divisor)), lamp.Size * .5f, lamp.Kind == "SUN");
            _emitters[i] = Samples(_lights[i], rig.AreaSamples);
        }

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
            return;
        }
        _maps = _lights.Take(4).Select(lamp => new FilmLightShadow(lamp.Position, lamp.Forward,
            lamp.Sun, lamp.Radius, center, extent)).ToArray();
    }

    public void DrawShadows(GltfPose pose, ReadOnlySpan<UiTextureId> textures, Func<UiTextureId, UiImageData> pixels)
    {
        if (_rays != null) UpdateTriangles(pose);
        else foreach (var map in _maps) map.Draw(pose, textures, pixels);
    }

    public Vector3 Key(Vector3 center)
    {
        var first = _lights[0];
        if (first.Sun || first.Forward != Vector3.Zero) return -first.Forward;
        Vector3 d = first.Position - center;
        return d.LengthSquared() < 1e-10f ? Vector3.UnitY : Vector3.Normalize(d);
    }

    private Vector2 SurfaceFactors(in GltfModel.Part part, Vector2 uv)
    {
        if (part.MetallicRoughnessImage < 0) return Vector2.One;
        var map = _model.Images[part.MetallicRoughnessImage].SampleClamped(uv);
        return new(map.Y, map.Z);
    }

    public Vector4 Shade(in UiMeshFragment hit, in UiMeshInstance instance, in UiMeshView view)
    {
        ref readonly var surface = ref _model.Parts[hit.SurfaceIndex];
        if (_denoiser != null)
        {
            int at = hit.Y * _stride + hit.X;
            _normalSamples![at] = hit.Normal;
            _albedoSamples![at] = UiSrgb.ToLinear(new(hit.BaseColor.X, hit.BaseColor.Y, hit.BaseColor.Z));
        }
        if (instance.Shader != UiMeshShader.Lit)
        {
            if (instance.Shader == UiMeshShader.Unlit && surface.Emission != Vector3.Zero)
                return Output(hit, surface.Emission);
            if (_radiance != null)
                _radiance[hit.Y * _stride + hit.X] = UiSrgb.ToLinear(new(hit.Color.X, hit.Color.Y, hit.Color.Z));
            return hit.Color;
        }
        var albedo = UiSrgb.ToLinear(new(hit.BaseColor.X, hit.BaseColor.Y, hit.BaseColor.Z));
        Vector3 n = hit.Normal, eye = view.Eye - hit.Position;
        eye /= Math.Max(eye.Length(), 1e-8f);
        float nv = Math.Max(.001f, Vector3.Dot(n, eye));
        var factors = SurfaceFactors(surface, hit.UV);
        float metallic = instance.Metallic * factors.Y;
        var reflectance = new Reflectance(surface, albedo, metallic, nv);
        var ambient = Vector3.Lerp(new(1.05f, .73f, .6f), new(.61f, .81f, 1.23f), n.Y * .5f + .5f);
        var rgb = _hemisphere.Length > 0
            ? albedo * (1 - metallic) * Indirect(hit)
            : albedo * ambient * _bounce;
        float rough = Math.Max(.07f, instance.Roughness * factors.X);
        for (int i = 0; i < _lights.Length; i++)
        {
            ref readonly var source = ref _lights[i];
            if (_emitters[i].Length > 0)
            {
                var center = Vector3.Normalize(source.Position - hit.Position);
                float visibility = i < _maps.Length ? 1 - _strength * (1 - _maps[i].Visibility(
                    hit.Position, n, Vector3.Dot(n, center))) : 1;
                rgb += Integrate(hit, eye, nv, reflectance, rough, source, _emitters[i]) * visibility;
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
            float k = (rough + 1) * (rough + 1) * .125f;
            float masking = .25f / ((nv * (1 - k) + k) * (smooth * (1 - k) + k));
            var direct = reflectance.Direct(nv, smooth, nh, vh, distribution * masking);
            float visible = i < _maps.Length ? 1 - _strength * (1 - _maps[i].Visibility(hit.Position, n, nl)) : 1;
            if (_rays != null)
                visible = Visibility(hit.Position, hit.FaceNormal, l,
                    source.Sun ? float.PositiveInfinity : (source.Position - hit.Position).Length());
            float weight = factor * smooth * visible;
            rgb += source.Radiance * direct * weight;
        }
        return Output(hit, rgb + surface.Emission);
    }

    private Vector4 Output(in UiMeshFragment hit, Vector3 rgb)
    {
        if (_radiance == null) return new(Display(rgb), 1);
        _radiance[hit.Y * _stride + hit.X] = rgb;
        return Vector4.UnitW;
    }

    private Vector3 Display(Vector3 rgb)
    {
        rgb *= _exposure;
        if (_display != null) return _display.Display(rgb);
        // Keep dark pigments linear and compress highlights as they approach white.
        var shoulder = Vector3.Max(Vector3.Zero, rgb - new Vector3(.4f));
        rgb = Vector3.Min(rgb, new Vector3(.4f)) + shoulder / (Vector3.One + shoulder * (1 / .6f));
        return UiSrgb.ToDisplay(rgb);
    }
}
