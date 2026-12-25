using System.Numerics;
using Duxel.Core;
using static System.MathF;
using static System.Numerics.Vector3;

namespace Duxel.Game;

/// <summary>Optional replacement for the built-in brush materials. Visibility is the fraction of the
/// sun visible at the sample, before applying shadow strength. The callback must be thread-safe.</summary>
public delegate Vector4 FilmShader(in UiMeshFragment fragment, in UiMeshView view, float visibility);

/// <summary>Paint a 3D layer with filtered sun shadows, a local light, and optional four-sample antialiasing.
/// Uses the camera viewport as a tile in the target. Reuse one painter across sequential draws.</summary>
public sealed partial class FilmPainter
{
    private static readonly Vector2[] Taps = Enumerable.Range(0, 20).Select(i =>
        new Vector2(Cos(2.399963f * i + .37f), Sin(2.399963f * i + .37f)) * Sqrt(i + .15f) * 1.03f).ToArray();
    private UiOffscreenSurface? _shadow;
    private UiOffscreenSurface? _layer;
    private int _busy;

    public void Draw(FilmCanvas canvas, UiMeshGeometry mesh, Camera3D camera, Lighting3D light, double seconds,
        bool antialias = true, Matrix4x4? world = null, ReadOnlySpan<Matrix4x4> joints = default, FilmShader? shader = null)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        ArgumentNullException.ThrowIfNull(mesh);
        var area = camera.Viewport;
        int left = checked((int)area.X), top = checked((int)area.Y);
        int width = checked((int)area.Width), height = checked((int)area.Height);
        if (area != new UiRect(left, top, width, height) || width <= 0 || height <= 0)
            throw new ArgumentException("Use a camera with an integer pixel viewport.", nameof(camera));
        if (light.PostEffects.Enabled)
            throw new ArgumentException("Apply post effects to the composed film or use MeshBatch.", nameof(light));
        if (light.LightGrid.Enabled)
            throw new ArgumentException("Use MeshBatch to draw with a light grid.", nameof(light));
        if (Interlocked.Exchange(ref _busy, 1) != 0)
            throw new InvalidOperationException("A painter cannot render recursively or concurrently.");
        try
        {
            var view = new UiMeshView(camera.ViewProjection, camera.Eye, light.Ambient, light.ToLight,
                light.Intensity, light.LightColor, light.FogDensity, light.FogColor, light.FogStart)
                { PointLight = light.PointLight };
            UiMeshInstance item = new(world ?? Matrix4x4.Identity, Vector4.One, Shader: UiMeshShader.Unlit);
            var sun = light.ShadowMap;
            if (sun.Enabled)
            {
                if (sun.Resolution is < 128 or > 4096 || sun.Strength > 1 ||
                    !float.IsFinite(sun.NormalBias + sun.Bias))
                    throw new ArgumentException("Use a valid sun shadow map.", nameof(light));
                if (_shadow?.Width != sun.Resolution) _shadow = new(sun.Resolution, sun.Resolution);
                _shadow.Clear(default);
                _shadow.DrawMesh(mesh, view with { ViewProjection = sun.ViewProjection }, [item], seconds,
                    joints: joints, parallelRows: true);
            }
            int scale = antialias ? 2 : 1;
            width = checked(width * scale);
            height = checked(height * scale);
            if (_layer?.Width != width || _layer.Height != height) _layer = new(width, height);
            _layer.Clear(default);
            var shading = view with { ShadowMap = sun, ToLight = Normalize(view.ToLight) };
            shader ??= Shade;
            Vector4 Sample(in UiMeshFragment f, in UiMeshInstance _, in UiMeshView __)
            {
                var n = Dot(f.Normal, shading.Eye - f.Position) < 0 ? -f.Normal : f.Normal;
                float visible = sun.Enabled ? Visibility(_shadow!, sun, f.Position, n, Dot(n, shading.ToLight)) : 1;
                return shader(f, shading, visible);
            }
            _layer.DrawMesh(mesh, view, [item], seconds, Sample, joints: joints, parallelRows: true);
            canvas.DrawLayer(_layer, left, top, antialias);
        }
        finally { Volatile.Write(ref _busy, 0); }
    }

    // Fixed disk taps keep the penumbra stable between frames. Bilinear comparison, not bilinear depth.
    private static float Visibility(UiOffscreenSurface map, UiShadowMap sun, Vector3 p, Vector3 n, float cosine)
    {
        var a = Transform(p + n * (sun.NormalBias * 1.16f), sun.ViewProjection);
        int w = map.Width;
        float u = (a.X * .5f + .5f) * w, v = (-a.Y * .5f + .5f) * w;
        if (!(u >= 6 && v >= 6 && u < w - 6 && v < w - 6 && a.Z is >= 0 and <= 1)) return 1;
        float level = a.Z - sun.Bias * (.84f + 1.38f * Saturate(1 - cosine));
        var z = map.Depth;
        float sum = 0;
        foreach (var t in Taps)
        {
            float x = u + t.X, y = v + t.Y;
            int i = (int)y * w + (int)x;
            float a0 = z[i], a1 = z[i + 1], a2 = z[i + w], a3 = z[i + w + 1];
            if (MathF.Min(MathF.Min(a0, a1), MathF.Min(a2, a3)) >= level + .00007f) { ++sum; continue; }
            if (MathF.Max(MathF.Max(a0, a1), MathF.Max(a2, a3)) <= level - .00048f) continue;
            sum += float.Lerp(float.Lerp(D(a0), D(a1), x - (int)x),
                float.Lerp(D(a2), D(a3), x - (int)x), y - (int)y);
        }
        return sum / Taps.Length;

        float D(float d) => Smooth(level - .00048f, level + .00007f, d);
    }

    private static float Saturate(float t) => Math.Clamp(t, 0, 1);
    private static float Smooth(float a, float b, float x)
    {
        var u = Saturate((x - a) / (b - a));
        return u * u * (3 - 2 * u);
    }
    private static float Roll(float v) => v <= .82f ? v : 1 - .18f * Exp((.82f - v) / .18f);
    private static Vector3 Unit(Vector3 v) => v.LengthSquared() > 1e-12f ? Normalize(v) : UnitY;

    /// <summary>Display-referred illustration shader. Bristle marks follow section UVs rather than the screen.</summary>
    public static Vector4 Shade(in UiMeshFragment f, in UiMeshView view, float visibility)
    {
        int id = (int)((f.UV.X + .25f) * .5f);
        var material = (FilmMaterial)id;
        var pigment = new Vector3(f.BaseColor.X, f.BaseColor.Y, f.BaseColor.Z);
        if (material == FilmMaterial.Luminous) return new(pigment, 1);
        var eye = Unit(view.Eye - f.Position);
        var n = Dot(f.Normal, eye) < 0 ? -f.Normal : f.Normal;
        float cosine = Dot(n, view.ToLight), edge = 1 - Saturate(Dot(n, eye));
        float vis = 1 - (1 - visibility) * view.ShadowMap.Strength;
        bool soft = material is FilmMaterial.Skin or FilmMaterial.Fabric or FilmMaterial.Fur;
        float diffuse = Smooth(soft ? -.52f : -.28f, 1, cosine);
        var lit = view.LightColor * (view.Intensity * vis);
        var hemi = Lerp(new(.74f, .54f, .47f), new(.75f, .89f, 1.16f), n.Y * .5f + .5f);
        var fill = hemi * view.Ambient;
        var light = fill + diffuse * lit;
        var specular = lit * Pow(Saturate(Dot(n, Unit(eye + view.ToLight))), material == FilmMaterial.Metal ? 66 : 29);
        var rim = lit * Smooth(-.36f, .7f, cosine);
        var local = view.PointLight;
        if (local.Intensity > 0)
        {
            var offset = local.Position - f.Position;
            var l = Unit(offset);
            float d = offset.LengthSquared() / (local.Range * local.Range);
            float falloff = Saturate(1 - d);
            var lamp = local.Color * (local.Intensity * falloff * falloff / (1 + d * 7));
            float facing = Dot(n, l);
            light += lamp * Smooth(soft ? -.68f : -.31f, 1, facing);
            specular += lamp * Pow(Saturate(Dot(n, Unit(eye + l))), 24);
            rim += lamp * Saturate(.5f + facing);
        }
        if (material is FilmMaterial.Hair or FilmMaterial.Fabric or FilmMaterial.Fur)
        {
            float u = (f.UV.X - 2 * id) * MathF.Tau, v = f.UV.Y;
            float strand = u * 21 + Sin(u * 5 + 9 * v) * .7f;
            float grain = Sin(strand) + .61f * Sin(2.86f * strand + v * 17);
            pigment *= 1 + grain * (material == FilmMaterial.Fabric ? .027f : .074f);
        }
        var c = light * pigment;
        c += material switch
        {
            FilmMaterial.Skin => .086f * specular + new Vector3(.15f, .052f, .026f) * (1 - Abs(cosine)) * vis,
            FilmMaterial.Hair => .21f * specular + (.035f + .18f * edge) * rim,
            FilmMaterial.Fabric => .036f * specular + (.041f * fill + .064f * rim) * edge,
            FilmMaterial.Metal => specular * (.84f * pigment + new Vector3(.59f)) + rim * pigment * edge * .36f,
            FilmMaterial.Fur => .048f * specular + .105f * rim * edge,
            FilmMaterial.Leather => .11f * specular,
            FilmMaterial.Lacquer => .42f * specular + .18f * fill * edge,
            _ => .024f * specular
        };
        c += (.18f * fill + .29f * rim) * (edge * edge * edge);
        if (view.FogDensity > 0)
        {
            var amount = MathF.Max(0, Distance(view.Eye, f.Position) - view.FogStart) * view.FogDensity;
            c = Lerp(c, view.FogColor, 1 - Exp(-amount));
        }
        return new(Roll(c.X), Roll(c.Y), Roll(c.Z), 1);
    }
}
