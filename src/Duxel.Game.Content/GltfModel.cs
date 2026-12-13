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
    public readonly record struct Part(int Node, int Skin, UiMeshGeometry Geometry, Material3D Material, int Image);
    internal readonly record struct Joint(int Node, Matrix4x4 InverseBind);
    internal readonly record struct Bone(int Index, int Parent, Matrix4x4 Rest);
    internal readonly Bone[] Bones;
    internal readonly Joint[][] Skins;
    internal readonly TransformTrack?[][] Curves;
    private readonly Part[] _parts;
    private readonly Clip[] _clips;
    private readonly UiImageData[] _images;
    public ReadOnlySpan<Part> Parts => _parts;
    public ReadOnlySpan<Clip> Clips => _clips;
    public ReadOnlySpan<UiImageData> Images => _images;
    public int NodeCount { get; }
    public int SkinCount => Skins.Length;
    public GltfPose CreatePose() => new(this);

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
    {
        ArgumentNullException.ThrowIfNull(stream);
        var context = ReadContext.Create(uri => new ArraySegment<byte>(resource?.Invoke(uri)
            ?? throw new InvalidDataException($"No model resource resolver for '{uri}'.")));
        context.Validation = SharpGLTF.Validation.ValidationMode.Strict;
        try { return new(context.ReadSchema2(stream)); }
        catch (Exception e) when (e is SharpGLTF.Validation.ModelException or System.Text.Json.JsonException
            or FormatException or ArgumentException or IndexOutOfRangeException or InvalidOperationException)
        {
            throw new InvalidDataException($"Invalid glTF model. {e.Message}", e);
        }
    }

    private GltfModel(ModelRoot model)
    {
        var scene = model.DefaultScene ?? throw new InvalidDataException("A glTF scene is required.");
        NodeCount = model.LogicalNodes.Count;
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
        var images = new List<UiImageData>();
        var imageIndices = new Dictionary<(Image, bool Opaque), int>();
        var geometries = new Dictionary<(MeshPrimitive Primitive, bool Skin), Part>();
        foreach (var node in Node.Flatten(scene))
        {
            AddBranch(node);
            if (node.Mesh == null) continue;
            foreach (var primitive in node.Mesh.Primitives)
            {
                var key = (primitive, node.Skin != null);
                if (!geometries.TryGetValue(key, out var imported))
                {
                    imported = Import(primitive, node.Skin != null, imageIndices, images);
                    geometries.Add(key, imported);
                }
                if (imported.Geometry.RequiredJoints > (node.Skin?.JointsCount ?? 0))
                    throw new InvalidDataException("A vertex refers to a missing skin joint.");
                parts.Add(imported with { Node = node.LogicalIndex, Skin = node.Skin?.LogicalIndex ?? -1 });
            }
        }
        if (parts.Count == 0) throw new InvalidDataException("No drawable meshes in the default scene.");
        _images = images.ToArray();
        _parts = parts.ToArray();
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
        _clips = model.LogicalAnimations.Select((a, i) => new Clip(a.Name ?? $"Clip {i + 1}", a.Duration)).ToArray();
        Curves = model.LogicalAnimations.Select(a => ordered.Select(n =>
        {
            var curves = n.GetCurveSamplers(a);
            return curves.HasTransformCurves ? new TransformTrack(n.LocalTransform, curves) : null;
        }).ToArray()).ToArray();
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
