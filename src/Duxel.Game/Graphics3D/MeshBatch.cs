using System.Numerics;
using Duxel.Core;

namespace Duxel.Game;

/// <summary>Use zero AlphaCutoff for opaque surfaces or a positive threshold for cutouts.</summary>
public readonly record struct Material3D(Vector4 Color, UiTextureId Texture = default, float Roughness = .75f,
    float Metallic = 0, float AlphaCutoff = .01f, UiMeshShader Shader = UiMeshShader.Lit)
{
    /// <summary>Optional tangent-space relief for offline model frames, resolved by the same texture provider.</summary>
    public UiTextureId NormalTexture { get; init; }
    public float NormalScale { get; init; } = 1;
    public UiMeshFaces Faces { get; init; }
    public int SurfaceIndex { get; init; }

    public static Material3D Solid(UiColor color, UiMeshShader shader = UiMeshShader.Lit) =>
        new(ToVector(color), Shader: shader);

    public static Vector4 ToVector(UiColor color)
    {
        var c = color.Rgba;
        return new Vector4(c & 255, (c >> 8) & 255, (c >> 16) & 255, c >> 24) / 255;
    }
}

public readonly record struct Lighting3D(Vector3 ToLight, Vector3 LightColor, float Ambient = .55f,
    float Intensity = .65f, Vector3 FogColor = default, float FogStart = 0, float FogDensity = 0)
{
    public static Lighting3D Daylight => new(new(-.45f, .8f, .38f), new(1, .97f, .91f));
    public UiPointLight PointLight { get; init; }
    public UiShadowMap ShadowMap { get; init; }
    public UiMeshPostEffects PostEffects { get; init; }

    /// <summary>Focus a square sun shadow map around the part of the world that matters.
    /// Snap the center in light space so sub-texel camera motion does not move the shadow grid.</summary>
    public UiShadowMap SunShadows(Vector3 focus, float width, float strength = .8f, int resolution = 1024)
    {
        if (!float.IsFinite(width) || width <= .01f || resolution is < 128 or > 4096 || !BitOperations.IsPow2(resolution) ||
            !float.IsFinite(strength) || strength is < 0 or > 1 || !float.IsFinite(focus.LengthSquared()) ||
            !float.IsFinite(ToLight.LengthSquared()) || ToLight.LengthSquared() < 1e-12f)
            throw new ArgumentException("A sun shadow map needs a finite focus, nonzero direction and valid extent.");
        var direction = Vector3.Normalize(ToLight);
        var up = MathF.Abs(direction.Y) > .99f ? Vector3.UnitZ : Vector3.UnitY;
        var view = Matrix4x4.CreateLookAt(focus + direction * width, focus, up);
        float texel = width / resolution;
        view.M41 = MathF.Round(view.M41 / texel) * texel;
        view.M42 = MathF.Round(view.M42 / texel) * texel;
        var projection = Matrix4x4.CreateOrthographic(width, width, .01f, 2 * width);
        var matrix = view * projection;
        if (!Matrix4x4.Invert(matrix, out _) || !float.IsFinite(matrix.GetDeterminant()))
            throw new ArgumentException("Degenerate sun shadow projection.");
        return new(matrix, strength, .5f / resolution, texel * 1.5f, resolution);
    }

    /// <summary>Projects casters onto a horizontal receiving plane along the sunlight direction.</summary>
    public Matrix4x4 ShadowPlane(float height)
    {
        if (ToLight.Y <= .0001f || !float.IsFinite(height))
            throw new ArgumentException("A ground shadow needs light above the horizon and a finite height.");
        float x = ToLight.X / ToLight.Y, z = ToLight.Z / ToLight.Y;
        return new(1, 0, 0, 0, -x, 0, -z, 0, 0, 0, 1, 0, height * x, height, height * z, 1);
    }
}

/// <summary>Collects opaque and alpha-tested objects, culls their bounds and groups shared geometry into indexed draws.</summary>
public sealed partial class MeshBatch
{
    private readonly record struct Group(UiMeshGeometry Mesh, UiTextureId Texture, Matrix4x4[]? Pose,
        UiTextureId NormalTexture, float NormalScale, UiMeshFaces Faces, int SurfaceIndex);
    private readonly Dictionary<Group, int> _groups = [];
    private readonly List<UiMeshInstanceBuffer> _instances = [];
    // Most objects repeat the group of the previous draw. Valid until Finish clears the groups.
    private Group _last;
    private int _lastIndex = -1;
    private UiMeshView _view;
    private bool _begun;

    public Camera3D Camera { get; private set; }
    public Lighting3D Lighting { get; private set; }
    public int Submitted { get; private set; }
    public int Culled { get; private set; }
    public int DrawCalls { get; private set; }
    public long Triangles { get; private set; }

    public void Begin(Camera3D camera, Lighting3D lighting)
    {
        if (_begun) throw new InvalidOperationException("Call End before starting another view.");
        if (camera.Viewport.Width <= 0) throw new ArgumentException("Expected an initialized camera.", nameof(camera));
        Camera = camera;
        Lighting = lighting;
        _view = new(camera.ViewProjection, camera.Eye, lighting.Ambient, lighting.ToLight, lighting.Intensity,
            lighting.LightColor, lighting.FogDensity, lighting.FogColor, lighting.FogStart)
        {
            PointLight = lighting.PointLight, ShadowMap = lighting.ShadowMap, PostEffects = lighting.PostEffects
        };
        Submitted = Culled = DrawCalls = 0;
        Triangles = 0;
        _begun = true;
    }

    /// <summary>Includes off-camera casters that can still cast into the active sun map.</summary>
    public bool Visible(Vector3 minimum, Vector3 maximum, in Matrix4x4 world)
    {
        if (!_begun) throw new InvalidOperationException("Call Begin first.");
        return Camera.Visible(minimum, maximum, world) || (_view.ShadowMap.Enabled &&
            Camera3D.Visible(minimum, maximum, world, _view.ShadowMap.ViewProjection));
    }

    /// <summary>The palette must remain unchanged until End. Posed meshes bypass rigid bounds culling.</summary>
    public bool Draw(UiMeshGeometry mesh, in Matrix4x4 world, Material3D material, Matrix4x4[]? palette = null)
    {
        if (!_begun) throw new InvalidOperationException("Call Begin first.");
        ArgumentNullException.ThrowIfNull(mesh);
        if ((palette?.Length ?? 0) < mesh.RequiredJoints || palette?.Length > 256)
            throw new ArgumentException("The skin pose does not match the mesh.", nameof(palette));
        if (mesh.RequiredJoints == 0 && !Visible(mesh.Minimum, mesh.Maximum, world))
        {
            Culled++;
            return false;
        }
        var key = new Group(mesh, material.Texture, palette, material.NormalTexture, material.NormalScale,
            material.Faces, material.SurfaceIndex);
        int index = _lastIndex;
        if (index < 0 || !_last.Equals(key))
        {
            if (!_groups.TryGetValue(key, out index))
            {
                index = _groups.Count;
                _groups.Add(key, index);
                if (index == _instances.Count) _instances.Add(new());
            }
            _last = key;
            _lastIndex = index;
        }
        _instances[index].Add(new(world, material.Color, material.Roughness, material.Metallic, material.AlphaCutoff, material.Shader));
        Submitted++;
        Triangles += mesh.Indices.Length / 3;
        return true;
    }

    public void Shadow(UiMeshGeometry mesh, in Matrix4x4 world, float height, UiColor color,
        Matrix4x4[]? palette = null, UiTextureId alphaMask = default, float alphaCutoff = .01f) =>
        Draw(mesh, world * Lighting.ShadowPlane(height), Material3D.Solid(color, UiMeshShader.Shadow)
            with { Texture = alphaMask, AlphaCutoff = alphaCutoff }, palette);

    public void End(UiImmediateContext ui, string layer, int depthScope = 1)
    {
        if (!_begun) throw new InvalidOperationException("Call Begin first.");
        try
        {
            var area = Camera.Viewport;
            var parent = ui.GetWindowDrawList().GetClipRect();
            float x = MathF.Max(parent.X, area.X), y = MathF.Max(parent.Y, area.Y);
            var clip = new UiRect(x, y, MathF.Min(parent.X + parent.Width, area.X + area.Width) - x,
                MathF.Min(parent.Y + parent.Height, area.Y + area.Height) - y);
            if (clip.Width <= 0 || clip.Height <= 0) return;
            // Preserve projection when a scrolling parent reveals only part of the viewport.
            var view = _view;
            if (clip != area)
            {
                var crop = Matrix4x4.CreateScale(area.Width / clip.Width, area.Height / clip.Height, 1)
                    * Matrix4x4.CreateTranslation((2 * (area.X - x) + area.Width) / clip.Width - 1,
                        1 - (2 * (area.Y - y) + area.Height) / clip.Height, 0);
                view = view with { ViewProjection = view.ViewProjection * crop };
            }
            var scene = new UiLayer3D(Matrix4x4.Identity) { Viewport = clip, DepthScopeId = depthScope };
            bool visible = ui.BeginLayer(layer, new(false, 1, default) { Scene3D = scene });
            try
            {
                if (!visible) return;
                var draw = ui.GetWindowDrawList();
                draw.PushClipRect(clip, false);
                try
                {
                    foreach (var (key, index) in _groups)
                    {
                        ui.SubmitMeshBuffer(key.Mesh, view, _instances[index], key.Texture, key.Pose);
                        DrawCalls++;
                    }
                }
                finally { draw.PopClipRect(); }
            }
            finally { ui.EndLayer(); }
        }
        finally { Finish(); }
    }

    private void Finish()
    {
        for (int i = 0; i < _groups.Count; i++) _instances[i].Clear();
        _groups.Clear();
        _last = default;
        _lastIndex = -1;
        _begun = false;
    }
}
