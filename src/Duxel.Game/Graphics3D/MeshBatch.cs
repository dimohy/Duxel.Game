using System.Numerics;
using System.Runtime.InteropServices;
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

    // The Studio runtime may still be pinned to a Core without the water program.
    private static readonly UiMeshShader WaterMode =
        Enum.TryParse<UiMeshShader>("Water", out var mode) ? mode : UiMeshShader.Shadow;
    private static readonly UiMeshShader ReflectionMode =
        Enum.TryParse<UiMeshShader>("ReflectiveWater", out var reflection) ? reflection : UiMeshShader.Shadow;
    private static readonly UiMeshShader RefractionMode =
        Enum.TryParse<UiMeshShader>("RefractiveWater", out var refraction) ? refraction : UiMeshShader.Shadow;
    private static readonly UiMeshShader DisturbedMode =
        Enum.TryParse<UiMeshShader>("DisturbedWater", out var disturbed) ? disturbed : UiMeshShader.Shadow;
    private delegate float SampleHeight(Vector2 metres, float strength, float phase, out Vector3 normal);
    private static readonly SampleHeight? WaterHeight =
        typeof(UiMeshInstance).GetMethod("WaterHeight")?.CreateDelegate<SampleHeight>();

    /// <summary>True when the loaded Core provides animated water instead of a tinted sheet.</summary>
    public static bool SupportsWater => WaterMode != UiMeshShader.Shadow;
    public static bool SupportsReflectiveWater => ReflectionMode != UiMeshShader.Shadow;
    public static bool SupportsWaterHeight => SupportsWater && WaterHeight != null;
    public static bool SupportsRefractiveWater => RefractionMode != UiMeshShader.Shadow && SupportsWaterHeight;
    public static bool SupportsDisturbedWater => DisturbedMode != UiMeshShader.Shadow && SupportsWaterHeight;
    // A fallback sheet still separates draws. Do not give every old projected shadow this behaviour.
    private bool StillWater { get; init; }
    internal bool DisplacesWater => SupportsRefractiveWater && Shader == RefractionMode;
    internal bool IsWater => Shader == UiMeshShader.Shadow ? StillWater :
        Shader == WaterMode || Shader == ReflectionMode || Shader == DisturbedMode || DisplacesWater;
    internal bool Blended => Shader == UiMeshShader.Shadow || IsWater;

    /// <summary>Translucent horizontal water with metre-space UVs. Wave strength and phase
    /// in turns are in [0,1]. Older runtimes draw the still, tinted sheet.</summary>
    public static Material3D Water(UiColor color, float strength, float phase) =>
        new(ToVector(color), Roughness: strength, Metallic: phase, Shader: WaterMode) { StillWater = !SupportsWater };

    /// <summary>The same lighting and metre UVs as Water. Local height and slope are supplied by
    /// WaterDisturbance3D.Deform. On older Core versions, keep the original mesh and Water.</summary>
    public static Material3D DisturbedWater(UiColor color, float strength, float phase) =>
        SupportsDisturbedWater ? new(ToVector(color), Roughness: strength, Metallic: phase, Shader: DisturbedMode)
            : Water(color, strength, phase);

    /// <summary>Draw a horizontal patch with the RGBA image from UiWaterReflection.
    /// Older renderers ignore the image and display a still sheet. The patch has normalized UVs.</summary>
    public static Material3D ReflectiveWater(UiColor color, float strength, float phase, UiTextureId reflection)
    {
        if (SupportsReflectiveWater && reflection == default)
            throw new ArgumentException("Supply a reflection texture.", nameof(reflection));
        return new(ToVector(color), SupportsReflectiveWater ? reflection : default, strength, phase, 0, ReflectionMode)
            { StillWater = !SupportsReflectiveWater };
    }

    /// <summary>A triangulated horizontal sheet. UV.X is the depth in metres and UV.Y the
    /// wave amplitude from 0 at a fixed bank to 1 on the open water. Supply a premultiplied
    /// view of submerged objects captured from the same camera before drawing the sheet.</summary>
    public static Material3D RefractiveWater(UiColor color, float strength, float phase, UiTextureId bed)
    {
        if (SupportsRefractiveWater && bed == default)
            throw new ArgumentException("Supply the submerged view.", nameof(bed));
        return new(ToVector(color), SupportsRefractiveWater ? bed : default, strength, phase, 0,
            SupportsRefractiveWater ? RefractionMode : UiMeshShader.Shadow) { StillWater = !SupportsRefractiveWater };
    }

    /// <summary>Sample open water before distance filtering using this material's strength and
    /// phase. Supply metre UVs for Water and world XZ for reflected or refracted water. A false
    /// result means that the material or runtime has no wave field. Height is relative to still water.</summary>
    public bool TrySampleWater(Vector2 metres, out float height, out Vector3 normal)
    {
        if (IsWater && Shader != UiMeshShader.Shadow && WaterHeight is { } sample)
        {
            height = sample(metres, Roughness, Metallic, out normal);
            return true;
        }
        height = 0;
        normal = Vector3.UnitY;
        return false;
    }

    /// <summary>Sample wind and local waves together. The wind uses the mesh UV in metres
    /// and the local field uses scene XZ. Height is relative to the undisturbed level.</summary>
    public bool TrySampleWater(Vector2 metres, WaterDisturbance3D field, Vector2 sceneXZ,
        out float height, out Vector3 normal)
    {
        ArgumentNullException.ThrowIfNull(field);
        if (!SupportsDisturbedWater || Shader == ReflectionMode || !TrySampleWater(metres, out height, out normal))
        {
            height = 0;
            normal = Vector3.UnitY;
            return false;
        }
        height += field.Sample(sceneXZ, out var gradient);
        if (gradient != Vector2.Zero)
            normal = Vector3.Normalize(normal / normal.Y - new Vector3(gradient.X, 0, gradient.Y));
        return true;
    }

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

    /// <summary>Lamp light, room light and visible sky from cells around the viewer. The GPU reads them for every lit pixel,
    /// so dusk and weather change only these settings and no mesh needs new colors. The default value uses none.</summary>
    public UiLightGridView LightGrid { get; init; }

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
        var matrix = MatrixProduct.Multiply(view, projection);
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

/// <summary>Collects visible meshes into indexed draws. A run of adjacent water instances
/// separates the groups before and after it, preserving the order of translucent sheets.</summary>
public sealed partial class MeshBatch
{
    // Resolve once against the loaded Core, including when this library was built with the older player package.
    private delegate void SetOffset(ref UiMeshInstance instance, int value);
    private static readonly SetOffset? SetJointOffset =
        typeof(UiMeshInstance).GetProperty("JointOffset")?.SetMethod?.CreateDelegate<SetOffset>();

    public static bool SupportsPoseBatching => SetJointOffset != null;

    /// <summary>Opt in to one draw for different poses of the same opaque or cutout mesh.
    /// Older runtimes keep separate draws. Repeated references to a pose share the same matrices.</summary>
    public bool BatchPoses { get; set; }

    private readonly record struct Group(UiMeshGeometry Mesh, UiTextureId Texture, Matrix4x4[]? Pose,
        UiTextureId NormalTexture, float NormalScale, UiMeshFaces Faces, int SurfaceIndex, bool Water, int Section);
    // One draw of the current view. Kept for the next one, so its storage can be filled again.
    private sealed class Bucket
    {
        public readonly UiMeshInstanceBuffer Instances = new();
        public Group Group;
        public float Nearest;
        public bool Cutout;
        private Dictionary<Matrix4x4[], int>? _offsets;
        private List<Matrix4x4>? _poses;

        public ReadOnlySpan<Matrix4x4> Joints => _poses is { Count: > 0 } ? CollectionsMarshal.AsSpan(_poses) : Group.Pose;

        public int PoseOffset(Matrix4x4[] palette)
        {
            _offsets ??= new(ReferenceEqualityComparer.Instance);
            _poses ??= [];
            if (_offsets.TryGetValue(palette, out int offset)) return offset;
            offset = _poses.Count;
            _poses.AddRange(palette.AsSpan());
            _offsets.Add(palette, offset);
            return offset;
        }

        public void Clear()
        {
            Instances.Clear();
            Group = default;
            _offsets?.Clear();
            _poses?.Clear();
        }
    }
    private readonly Dictionary<Group, int> _groups = [];
    private readonly List<Bucket> _buckets = [];
    private ulong[] _order = [];
    // Blended surfaces keep their order relative to everything submitted before them.
    private int _firstBlended;
    // Most objects repeat the group of the previous draw. Valid until Finish clears the groups.
    private Group _last;
    private int _lastIndex = -1;
    private UiMeshView _view;
    // How far outside each camera plane a caster can start and still shade something in view.
    private Vector4 _casterSides, _casterEnds;
    private bool _begun;

    public Camera3D Camera { get; private set; }
    public Lighting3D Lighting { get; private set; }
    public int Submitted { get; private set; }
    public int Culled { get; private set; }
    public int DrawCalls { get; private set; }
    public long Triangles { get; private set; }

    /// <summary>Draw the nearest groups first and those with a texture cutout last, so that the depth test can reject
    /// what they hide. Otherwise groups keep the order of their first instance. The order decides which surface
    /// shows where several lie in exactly the same plane, and while the layer around the scene fades.</summary>
    public bool NearestFirst { get; set; }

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
        _firstBlended = int.MaxValue;
        if (lighting.ShadowMap.Enabled) FindCasters(lighting.ShadowMap);
        _begun = true;
    }

    private void FindCasters(in UiShadowMap map)
    {
        var sun = map.ViewProjection;
        var (x, y, z) = (new Vector3(sun.M11, sun.M21, sun.M31), new Vector3(sun.M12, sun.M22, sun.M32),
            new Vector3(sun.M13, sun.M23, sun.M33));
        // Sunlight travels along the only direction that leaves the position in the map unchanged.
        var direction = Vector3.Cross(x, y);
        float area = direction.Length();
        if (Vector3.Dot(direction, z) < 0) direction = -direction;
        // The filter reads up to two texels around a point that the normal bias has moved.
        float reach = map.NormalBias + 5f / map.Resolution * (x.Length() + y.Length()) / area;
        var view = _view.ViewProjection;
        _casterSides = Range(ClipReach.SidePlanes(view.X), ClipReach.SidePlanes(view.Y), ClipReach.SidePlanes(view.Z));
        _casterEnds = Range(ClipReach.EndPlanes(view.X), ClipReach.EndPlanes(view.Y), ClipReach.EndPlanes(view.Z));

        Vector4 Range(Vector4 a, Vector4 b, Vector4 c)
        {
            var outside = Vector4.SquareRoot(a * a + b * b + c * c) * reach + new Vector4(1e-5f);
            // A shadow that travels towards the visible side of a plane can cross it from any distance.
            var towards = a * direction.X + b * direction.Y + c * direction.Z;
            bool parallel = sun is { M14: 0, M24: 0, M34: 0 } && float.IsFinite(reach);
            return parallel ? Vector4.ConditionalSelect(Vector4.GreaterThan(towards, Vector4.Zero), Vector4.PositiveInfinity, outside)
                : Vector4.PositiveInfinity;
        }
    }

    /// <summary>Includes off-camera casters whose shadow can still reach something in view.</summary>
    public bool Visible(Vector3 minimum, Vector3 maximum, in Matrix4x4 world)
    {
        if (!_begun) throw new InvalidOperationException("Call Begin first.");
        return Passes(minimum, maximum, world, out _) != 0;
    }

    private UiMeshPasses Passes(Vector3 minimum, Vector3 maximum, in Matrix4x4 world, out float nearest,
        bool displacesWater = false)
    {
        var reach = new ClipReach(minimum, maximum, MatrixProduct.Multiply(world, _view.ViewProjection));
        nearest = reach.Nearest;
        if (displacesWater)
        {
            // The sum of the full-strength wave amplitudes is below 18 cm. Displacement
            // happens in world Y after the model transform, even for scaled water grids.
            var vp = _view.ViewProjection;
            var lift = new Vector4(vp.M21, vp.M22, vp.M23, vp.M24) * .18f;
            return reach.Inside(Vector4.Abs(ClipReach.SidePlanes(lift)) + new Vector4(1e-5f),
                Vector4.Abs(ClipReach.EndPlanes(lift)) + new Vector4(1e-5f)) ? UiMeshPasses.Camera : 0;
        }
        if (!_view.ShadowMap.Enabled) return reach.Visible ? UiMeshPasses.All : 0;
        bool casts = reach.Inside(_casterSides, _casterEnds)
            && Camera3D.Visible(minimum, maximum, world, _view.ShadowMap.ViewProjection);
        return (reach.Visible ? UiMeshPasses.Camera : 0) | (casts ? UiMeshPasses.Shadow : 0);
    }

    /// <summary>The palette must remain unchanged until End. Posed meshes bypass rigid bounds culling.</summary>
    public bool Draw(UiMeshGeometry mesh, in Matrix4x4 world, Material3D material, Matrix4x4[]? palette = null)
    {
        if (!_begun) throw new InvalidOperationException("Call Begin first.");
        ArgumentNullException.ThrowIfNull(mesh);
        if ((palette?.Length ?? 0) < mesh.RequiredJoints || palette?.Length > 256)
            throw new ArgumentException("The skin pose does not match the mesh.", nameof(palette));
        var passes = Passes(mesh.Minimum, mesh.Maximum, world, out float nearest, material.DisplacesWater);
        if (mesh.RequiredJoints > 0) passes = UiMeshPasses.All;
        else if (passes == 0)
        {
            Culled++;
            return false;
        }
        bool combine = BatchPoses && SupportsPoseBatching && mesh.RequiredJoints > 0 && !material.Blended;
        var key = new Group(mesh, material.Texture, combine ? null : palette, material.NormalTexture, material.NormalScale,
            material.Faces, material.SurfaceIndex, material.IsWater, _last.Section);
        int index = _lastIndex;
        if (index < 0 || !_last.Equals(key))
        {
            // The same mesh may occur on both sides of the water. Reusing a bucket
            // across that boundary would move the later instance in front of the sheet.
            if (key.Water || _last.Water) key = key with { Section = key.Section + 1 };
            if (!_groups.TryGetValue(key, out index))
            {
                index = _groups.Count;
                _groups.Add(key, index);
                if (index == _buckets.Count) _buckets.Add(new());
                (_buckets[index].Group, _buckets[index].Nearest, _buckets[index].Cutout) = (key, float.MaxValue, false);
            }
            _last = key;
            _lastIndex = index;
        }
        var bucket = _buckets[index];
        var instance = new UiMeshInstance(world, material.Color, material.Roughness, material.Metallic, material.AlphaCutoff, material.Shader);
        if (combine) SetJointOffset!(ref instance, bucket.PoseOffset(palette!));
        bucket.Instances.Add(instance, passes);
        if ((passes & UiMeshPasses.Camera) != 0) bucket.Nearest = MathF.Min(bucket.Nearest, nearest);
        bucket.Cutout |= material.AlphaCutoff > 0 && material.Texture != default;
        if (material.Blended) _firstBlended = Math.Min(_firstBlended, index);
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
                view = view with { ViewProjection = MatrixProduct.Multiply(view.ViewProjection, crop) };
            }
            var scene = new UiLayer3D(Matrix4x4.Identity) { Viewport = clip, DepthScopeId = depthScope, LightGrid = Lighting.LightGrid };
            bool visible = ui.BeginLayer(layer, new(false, 1, default) { Scene3D = scene });
            try
            {
                if (!visible) return;
                var draw = ui.GetWindowDrawList();
                draw.PushClipRect(clip, false);
                try
                {
                    foreach (ulong entry in Arrange())
                    {
                        var bucket = _buckets[(int)(uint)entry];
                        var group = bucket.Group;
                        ui.SubmitMeshBuffer(group.Mesh, view, bucket.Instances, group.Texture, bucket.Joints);
                        DrawCalls++;
                    }
                }
                finally { draw.PopClipRect(); }
            }
            finally { ui.EndLayer(); }
        }
        finally { Finish(); }
    }

    // Each entry holds the index of a group in its lower half. The upper half sorts groups with holes last, because
    // the GPU can reject hidden surfaces earlier when it does not have to look for holes.
    private ReadOnlySpan<ulong> Arrange()
    {
        int count = _groups.Count;
        if (_order.Length < count) _order = new ulong[Math.Max(count, 2 * _order.Length)];
        for (int i = 0; i < count; i++)
        {
            uint depth = BitConverter.SingleToUInt32Bits(MathF.Max(0, _buckets[i].Nearest));
            _order[i] = (_buckets[i].Cutout ? 1ul << 63 : 0) | (ulong)depth << 32 | (uint)i;
        }
        if (NearestFirst) _order.AsSpan(0, Math.Min(count, _firstBlended)).Sort();
        return _order.AsSpan(0, count);
    }

    private void Finish()
    {
        for (int i = 0; i < _groups.Count; i++) _buckets[i].Clear();
        _groups.Clear();
        _last = default;
        _lastIndex = -1;
        _begun = false;
    }
}
