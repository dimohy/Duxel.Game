using System.Buffers;
using System.Numerics;
using Duxel.Core;
using SharpGLTF.Animations;
using SharpGLTF.Schema2;

namespace Duxel.Game.Content;

public sealed partial class GltfModel
{
    internal readonly record struct Delta(int Index, Vector3 Position, Vector3 Normal);
    internal sealed record Morph(int PartIndex, float[] Rest, ICurveSampler<float[]>?[] Tracks);

    private static Delta[][] Targets(MeshPrimitive primitive, int count)
    {
        int n = primitive.MorphTargetsCount;
        if (n == 0) return [];
        if (n > 256 || (long)n * count > 16_777_216)
            throw new InvalidDataException("A primitive supports up to 256 shapes and 16M vertex/shape pairs.");
        var targets = new Delta[n][];
        for (int i = 0; i < n; ++i)
        {
            var attributes = primitive.GetMorphTargetAccessors(i);
            var positions = attributes.GetValueOrDefault("POSITION")?.AsVector3Array();
            var normals = attributes.GetValueOrDefault("NORMAL")?.AsVector3Array();
            if ((positions != null && positions.Count != count) || (normals != null && normals.Count != count))
                throw new InvalidDataException("The shape and the base triangle mesh must have the same vertex count.");
            if (attributes.Keys.Any(k => k is not ("POSITION" or "NORMAL" or "TANGENT")))
                throw new NotSupportedException("Only position and normal morphs are supported. Tangents are derived from UVs.");
            var deltas = new List<Delta>();
            for (int j = 0; j < count; j++)
            {
                var position = positions?[j] ?? default;
                var normal = normals?[j] ?? default;
                if (!float.IsFinite(position.LengthSquared()) || !float.IsFinite(normal.LengthSquared()))
                    throw new InvalidDataException("Non-finite morph target.");
                if (position != default || normal != default) deltas.Add(new(j, position, normal));
            }
            targets[i] = deltas.ToArray();
        }
        return targets;
    }

    private Morph[] BindMorphs(ModelRoot model)
    {
        var result = new List<Morph>();
        for (int i = 0; i < _parts.Length; i++)
        {
            ref readonly var part = ref _parts[i];
            if (part.MorphTargetCount == 0) continue;
            var node = model.LogicalNodes[part.Node];
            var weights = node.MorphWeights;
            var rest = weights is { Count: > 0 } ? weights.ToArray() : new float[part.MorphTargetCount];
            if (rest.Length != part.MorphTargetCount)
                throw new InvalidDataException("Provide one rest weight per shape.");
            var tracks = model.LogicalAnimations.Select(anim =>
                node.GetCurveSamplers(anim).GetMorphingSampler<float[]>()?.CreateCurveSampler(isolateMemory: true)).ToArray();
            result.Add(new(i, rest, tracks));
        }
        return result.ToArray();
    }

    // Add shape deltas in mesh space, before joint skinning. Publish a new immutable mesh only when
    // weights actually change. The actor, all of its shadow passes and the camera share one result.
    internal static UiMeshGeometry Deform(in Part part, ReadOnlySpan<float> weights)
    {
        if (!weights.ContainsAnyExcept(0f)) return part.Geometry;
        var original = part.Geometry.Vertices;
        var array = ArrayPool<UiMeshVertex>.Shared.Rent(original.Length);
        try
        {
            var vertices = array.AsSpan(0, original.Length);
            original.CopyTo(vertices);
            for (int j = 0; j < weights.Length; ++j)
            {
                float weight = weights[j];
                if (!float.IsFinite(weight)) throw new InvalidDataException("Non-finite shape weight.");
                if (weight == 0) continue;
                foreach (ref readonly var delta in part.Shapes[j].AsSpan())
                {
                    ref var v = ref vertices[delta.Index];
                    v = v with { Position = v.Position + weight * delta.Position, Normal = v.Normal + weight * delta.Normal };
                }
            }
            for (int j = 0; j < vertices.Length; j++)
            {
                ref var v = ref vertices[j];
                var n = v.Normal;
                v = v with { Normal = n.LengthSquared() > 1e-12f ? Vector3.Normalize(n) : original[j].Normal };
            }
            return new UiMeshGeometry(vertices, part.Geometry.Indices);
        }
        finally { ArrayPool<UiMeshVertex>.Shared.Return(array); }
    }
}