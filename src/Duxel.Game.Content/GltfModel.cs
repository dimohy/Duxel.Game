using System.Numerics;
using Duxel.Core;
using SharpGLTF.Animations;
using SharpGLTF.Schema2;
using SharpGLTF.Transforms;

namespace Duxel.Game.Content;

/// <summary>Shared glTF geometry and animation curves. Each independently animated actor creates a pose.</summary>
public sealed partial class GltfModel
{
    public readonly record struct Clip(string Name, float Duration);
    /// <summary>Joint node and its nearest ancestor joint in the scene. A root has parent -1.</summary>
    public readonly record struct SkeletonJoint(int Node, int Parent);
    /// <summary>Projection attached to a node in the default scene. Angles are in radians.
    /// OrthographicHeight is zero for a perspective camera.</summary>
    public readonly record struct Camera(string Name, int Node, float VerticalFov, float OrthographicHeight,
        float Near, float Far);
    public readonly record struct Part(int Node, int Skin, UiMeshGeometry Geometry, Material3D Material, int Image)
    {
        public string? MaterialName { get; init; }
        /// <summary>A backdrop visible to the film camera but excluded from shadow and secondary rays.</summary>
        public bool CameraOnly { get; init; }
        public int NormalImage { get; init; } = -1;
        /// <summary>Linear roughness in G and metallic in B. Multiply by Material's factors before shading.</summary>
        public int MetallicRoughnessImage { get; init; } = -1;
        /// <summary>Linear radiance, including KHR_materials_emissive_strength values above one.</summary>
        public Vector3 Emission { get; init; }
        public float SpecularFactor { get; init; } = 1;
        public Vector3 SpecularColor { get; init; } = Vector3.One;
        public Vector3 SheenColor { get; init; }
        public float SheenRoughness { get; init; }
        /// <summary>KHR_materials_anisotropy. Rotation is in radians in the mesh tangent plane.</summary>
        public float AnisotropyStrength { get; init; }
        public float AnisotropyRotation { get; init; }
        public int AnisotropyImage { get; init; } = -1;
        internal bool CyclesAnisotropy { get; init; }
        internal Vector4[]? Tangents { get; init; }
        public float Ior { get; init; } = 1.5f;
        internal Delta[][] Shapes { get; init; } = [];
        public int MorphTargetCount => Shapes?.Length ?? 0;
    }
    internal readonly record struct Joint(int Node, Matrix4x4 InverseBind);
    internal readonly record struct Bone(int Index, int Parent, Matrix4x4 Rest);
    internal readonly Bone[] Bones;
    internal readonly Joint[][] Skins;
    internal readonly Morph[] Morphs;
    internal readonly TransformTrack?[][] Curves;
    private readonly Part[] _parts;
    private readonly Clip[] _clips;
    private readonly Camera[] _cameras;
    private readonly UiImageData[] _images;
    private readonly string?[] _names;
    private readonly SkeletonJoint[] _skeleton;
    public ReadOnlySpan<SkeletonJoint> Skeleton => _skeleton;
    public ReadOnlySpan<Part> Parts => _parts;
    public ReadOnlySpan<Clip> Clips => _clips;
    public ReadOnlySpan<Camera> Cameras => _cameras;
    public ReadOnlySpan<UiImageData> Images => _images;
    internal FilmViewTransform? ViewTransform { get; }
    public int NodeCount { get; }
    public int SkinCount => Skins.Length;
    public GltfPose CreatePose() => new(this);
    public ReadOnlySpan<string?> NodeNames => _names;

    /// <summary>Locate an attachment by its exact name in the animated scene. Duplicate names are ambiguous.</summary>
    public int FindNode(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        int result = -1;
        foreach (var b in Bones)
        {
            if (_names[b.Index] != name) continue;
            if (result != -1) throw new InvalidDataException($"More than one scene node is named '{name}'.");
            result = b.Index;
        }
        return result >= 0 ? result : throw new InvalidDataException($"Missing scene node '{name}'.");
    }

    /// <summary>Loads .glb or .gltf with embedded content or sidecars in the model directory.</summary>
    public static GltfModel Load(string path)
    {
        var file = Path.GetFullPath(path);
        var folder = Path.GetDirectoryName(file)!;
        using var stream = File.OpenRead(file);
        return Read(stream, uri =>
        {
            string relative = Uri.UnescapeDataString(uri).Replace('\\', '/');
            if (Path.IsPathRooted(relative) || relative.Contains(':') || relative.Split('/').Any(s => s is "" or "." or ".."))
                throw new InvalidDataException("Model resources must stay in the model directory.");
            return File.ReadAllBytes(Path.GetFullPath(relative, folder));
        });
    }

    /// <summary>Reads a self-contained model. Supply a resolver to support external resources.</summary>
    public static GltfModel Read(Stream stream, Func<string, byte[]>? resource = null)
        => Read(stream, resource, displayColors: false);

    /// <summary>Use display colors for the offscreen film renderer. This also binds tangent-space normal textures.</summary>
    public static GltfModel Read(Stream stream, Func<string, byte[]>? resource, bool displayColors)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var context = ReadContext.Create(uri => new ArraySegment<byte>(resource?.Invoke(uri)
            ?? throw new InvalidDataException($"No model resource resolver for '{uri}'.")));
        context.Validation = SharpGLTF.Validation.ValidationMode.Strict;
        try
        {
            using var expanded = GltfMeshCompression.ExpandIfNeeded(stream);
            return new(context.ReadSchema2(expanded ?? stream), displayColors);
        }
        catch (Exception e) when (e is SharpGLTF.Validation.ModelException or System.Text.Json.JsonException
            or FormatException or ArgumentException or IndexOutOfRangeException or InvalidOperationException)
        {
            throw new InvalidDataException($"Invalid glTF model. {e.Message}", e);
        }
    }

    private GltfModel(ModelRoot model, bool displayColors)
    {
        var scene = model.DefaultScene ?? throw new InvalidDataException("A glTF scene is required.");
        if (displayColors && scene.Extras is System.Text.Json.Nodes.JsonObject extra &&
            extra["duxelViewRGB33"] is { } lut)
            ViewTransform = new FilmViewTransform(lut.GetValue<string>());
        NodeCount = model.LogicalNodes.Count;
        _names = model.LogicalNodes.Select(n => n.Name).ToArray();
        var ordered = new List<Node>();
        var visited = new HashSet<Node>();
        void AddBranch(Node root)
        {
            var pending = new Stack<Node>();
            for (Node? node = root; node != null && visited.Add(node); node = node.VisualParent)
                pending.Push(node);
            while (pending.TryPop(out var node)) ordered.Add(node);
        }
        var parts = new List<Part>();
        var cameras = new List<Camera>();
        var images = new List<UiImageData>();
        var imageIndices = new Dictionary<(Image, bool Opaque), int>();
        var geometries = new Dictionary<(MeshPrimitive Primitive, bool Skin), Part>();
        foreach (var node in Node.Flatten(scene))
        {
            AddBranch(node);
            if (node.Camera is { } lens)
            {
                string name = node.Name ?? lens.Name ?? $"Camera {cameras.Count + 1}";
                cameras.Add(lens.Settings switch
                {
                    CameraPerspective p => new(name, node.LogicalIndex, p.VerticalFOV, 0, p.ZNear, p.ZFar),
                    CameraOrthographic o => new(name, node.LogicalIndex, 0, 2 * o.YMag, o.ZNear, o.ZFar),
                    _ => throw new NotSupportedException($"Unknown projection in camera '{name}'.")
                });
            }
            if (node.Mesh == null) continue;
            bool cameraOnly = HasFlag(node.Extras, "duxelCameraOnly");
            foreach (var primitive in node.Mesh.Primitives)
            {
                var key = (primitive, node.Skin != null);
                if (!geometries.TryGetValue(key, out var imported))
                {
                    imported = Import(primitive, node.Skin != null, imageIndices, images, displayColors);
                    geometries.Add(key, imported);
                }
                if (imported.Geometry.RequiredJoints > (node.Skin?.JointsCount ?? 0))
                    throw new InvalidDataException("A vertex refers to a missing skin joint.");
                parts.Add(imported with { Node = node.LogicalIndex, Skin = node.Skin?.LogicalIndex ?? -1, CameraOnly = cameraOnly });
            }
        }
        if (parts.Count == 0) throw new InvalidDataException("No drawable meshes in the default scene.");
        _images = images.ToArray();
        _cameras = cameras.ToArray();
        _parts = parts.ToArray();
        Morphs = BindMorphs(model);
        Skins = new Joint[model.LogicalSkins.Count][];
        foreach (var skin in model.LogicalSkins)
        {
            if (skin.JointsCount is < 1 or > 256) throw new NotSupportedException("A skin needs 1 to 256 joints.");
            var joints = Skins[skin.LogicalIndex] = new Joint[skin.JointsCount];
            for (int i = 0; i < joints.Length; i++)
            {
                var (node, inverse) = skin.GetJoint(i);
                AddBranch(node);
                joints[i] = new(node.LogicalIndex, inverse);
            }
        }
        Bones = ordered.Select(n => new Bone(n.LogicalIndex, n.VisualParent?.LogicalIndex ?? -1, n.LocalMatrix)).ToArray();
        _skeleton = BuildSkeleton();
        _clips = model.LogicalAnimations.Select((a, i) => new Clip(a.Name ?? $"Clip {i + 1}", a.Duration)).ToArray();
        Curves = model.LogicalAnimations.Select(a => ordered.Select(n =>
        {
            var curves = n.GetCurveSamplers(a);
            return curves.HasTransformCurves ? new TransformTrack(n.LocalTransform, curves) : null;
        }).ToArray()).ToArray();
    }

    private SkeletonJoint[] BuildSkeleton()
    {
        // Include only the skins in use. An exported rig can have unweighted helper nodes
        // between joints, and multiple mesh parts may share a skin or an entire skeleton.
        var nodes = _parts.Where(p => p.Skin >= 0).Select(p => p.Skin).Distinct()
            .SelectMany(s => Skins[s]).Select(j => j.Node).ToHashSet();
        if (nodes.Count == 0) return [];
        int[] ancestor = new int[NodeCount];
        var result = new List<SkeletonJoint>(nodes.Count);
        foreach (var bone in Bones)
        {
            int parent = bone.Parent < 0 ? -1 : ancestor[bone.Parent];
            bool joint = nodes.Contains(bone.Index);
            ancestor[bone.Index] = joint ? bone.Index : parent;
            if (joint) result.Add(new(bone.Index, parent));
        }
        return result.ToArray();
    }

    // Decode the glTF accessors once. Each pose samples the same immutable curves
    // without reading buffers or allocating a key array for every moving bone.
    internal sealed class TransformTrack(AffineTransform rest, NodeCurveSamplers curves)
    {
        private readonly ICurveSampler<Vector3>? _scale = Decode(curves.Scale, Vector3.Lerp);
        private readonly ICurveSampler<Quaternion>? _rotation = Decode(curves.Rotation, Quaternion.Slerp);
        private readonly ICurveSampler<Vector3>? _translation = Decode(curves.Translation, Vector3.Lerp);

        private static ICurveSampler<T>? Decode<T>(IAnimationSampler<T>? sampler, Func<T,T,float,T> blend)
            where T : struct => sampler?.InterpolationMode switch
        {
            null => null,
            AnimationInterpolationMode.CUBICSPLINE => sampler.CreateCurveSampler(isolateMemory: true),
            _ => new Keyframes<T>(sampler.GetLinearKeys().ToArray(),
                sampler.InterpolationMode == AnimationInterpolationMode.STEP ? null : blend)
        };

        private sealed class Keyframes<T>((float Time, T Value)[] keys, Func<T,T,float,T>? blend) : ICurveSampler<T>
        {
            public T GetPoint(float time)
            {
                int lo = 0, hi = keys.Length - 1;
                if (time <= keys[0].Time) return keys[0].Value;
                if (time >= keys[hi].Time) return keys[hi].Value;
                while (hi - lo > 1)
                {
                    int mid = lo + (hi - lo) / 2;
                    if (time < keys[mid].Time) hi = mid;
                    else lo = mid;
                }
                if (blend == null) return keys[lo].Value;
                float t = (time - keys[lo].Time) / (keys[hi].Time - keys[lo].Time);
                return blend(keys[lo].Value, keys[hi].Value, t);
            }
        }

        internal Matrix4x4 Sample(float time) => new AffineTransform(
            _scale?.GetPoint(time) ?? rest.Scale,
            _rotation?.GetPoint(time) ?? rest.Rotation,
            _translation?.GetPoint(time) ?? rest.Translation).Matrix;
    }
}
