using System.Numerics;
using System.Runtime.InteropServices;
using Duxel.Core;
using SharpGLTF.Schema2;
using StbImageSharp;

namespace Duxel.Game.Content;

public sealed partial class GltfModel
{
    private static Part Import(MeshPrimitive primitive, bool skinned,
        Dictionary<(Image, bool Opaque), int> imageIndices, List<UiImageData> images)
    {
        if (primitive.DrawPrimitiveType is not (PrimitiveType.TRIANGLES or PrimitiveType.TRIANGLE_STRIP or PrimitiveType.TRIANGLE_FAN))
            throw new NotSupportedException("The 3D renderer accepts triangle primitives.");
        if (primitive.MorphTargetsCount != 0) throw new NotSupportedException("Morph targets are not supported.");
        var source = primitive.Material;
        if (source?.Alpha == AlphaMode.BLEND)
            throw new NotSupportedException("Use opaque or alpha-tested materials for the depth-writing pass.");
        var color = source?.FindChannel("BaseColor");
        var metal = source?.FindChannel("MetallicRoughness");
        var material = new Material3D(color?.Color ?? Vector4.One,
            Roughness: metal?.GetFactor("RoughnessFactor") ?? 1,
            Metallic: metal?.GetFactor("MetallicFactor") ?? 1,
            AlphaCutoff: source?.Alpha == AlphaMode.MASK ? source.AlphaCutoff : 0,
            Shader: source?.Unlit == true ? UiMeshShader.Unlit : UiMeshShader.Lit);
        var transform = color?.TextureTransform;
        int channel = transform?.TextureCoordinateOverride ?? color?.TextureCoordinate ?? 0;
        var positions = primitive.GetVertexAccessor("POSITION")?.AsVector3Array()
            ?? throw new InvalidDataException("glTF primitive has no positions.");
        var normals = primitive.GetVertexAccessor("NORMAL")?.AsVector3Array();
        var uvs = primitive.GetVertexAccessor($"TEXCOORD_{channel}")?.AsVector2Array();
        var colors = primitive.GetVertexAccessor("COLOR_0")?.AsColorArray(1);
        var joints = skinned ? primitive.GetVertexAccessor("JOINTS_0")?.AsVector4Array() : null;
        var weights = skinned ? primitive.GetVertexAccessor("WEIGHTS_0")?.AsVector4Array() : null;
        if (skinned && (joints == null || weights == null || primitive.GetVertexAccessor("JOINTS_1") != null))
            throw new NotSupportedException("Skinned primitives need one set of four joint indices and weights.");

        int image = -1;
        if (color?.Texture?.PrimaryImage is { } diffuse)
        {
            if (uvs == null) throw new InvalidDataException("Missing texture coordinates for base color.");
            var key = (Image: diffuse, Opaque: material.AlphaCutoff == 0);
            if (!imageIndices.TryGetValue(key, out image))
            {
                image = images.Count;
                imageIndices.Add(key, image);
                var data = Decode(diffuse);
                // glTF OPAQUE ignores alpha. Preserve the original RGB even if the UI
                // texture uploader premultiplies transparent pixels. A MASK material
                // sampling the same image still needs its original alpha channel.
                if (key.Opaque)
                    for (int i = 3; i < data.RgbaPixels.Length; i += 4) data.RgbaPixels[i] = 255;
                images.Add(data);
            }
        }
        var indices = new List<uint>();
        var generatedNormals = normals == null ? new Vector3[positions.Count] : null;
        foreach (var (a, b, c) in primitive.GetTriangleIndices())
        {
            indices.Add((uint)a);
            indices.Add((uint)b);
            indices.Add((uint)c);
            if (generatedNormals == null) continue;
            var face = Vector3.Cross(positions[b] - positions[a], positions[c] - positions[a]);
            generatedNormals[a] += face;
            generatedNormals[b] += face;
            generatedNormals[c] += face;
        }
        var vertices = new UiMeshVertex[positions.Count];
        for (int i = 0; i < vertices.Length; i++)
        {
            Vector3 normal = normals?[i] ?? generatedNormals![i];
            normal = normal.LengthSquared() > 1e-12f ? Vector3.Normalize(normal) : Vector3.UnitY;
            Vector2 uv = uvs?[i] ?? default;
            if (transform != null) uv = Vector2.Transform(uv, transform.Matrix);
            var rgba = colors?[i] ?? Vector4.One;
            var tint = new UiColor(Byte(rgba.X), Byte(rgba.Y), Byte(rgba.Z), Byte(rgba.W));
            uint packed = 0;
            var weight = weights?[i] ?? default;
            if (joints != null)
            {
                var joint = joints[i];
                for (int k = 0; k < 4; k++)
                {
                    if (joint[k] is < 0 or > 255 || joint[k] != MathF.Truncate(joint[k]))
                        throw new NotSupportedException("Joint indices must fit in a byte.");
                    packed |= (uint)joint[k] << (8 * k);
                }
                float sum = Vector4.Dot(weight, Vector4.One);
                if (!(sum > 0)) throw new InvalidDataException("Missing vertex skin weights.");
                weight /= sum;
            }
            vertices[i] = new(positions[i], normal, uv, tint, packed, weight);
        }
        return new(-1, -1, new(vertices, CollectionsMarshal.AsSpan(indices)), material, image);
    }

    private static byte Byte(float v) => (byte)MathF.Round(Math.Clamp(v, 0, 1) * 255);

    private static UiImageData Decode(Image image)
    {
        using var data = new MemoryStream(image.Content.Content.ToArray(), writable: false);
        try
        {
            var info = ImageInfo.FromStream(data);
            if (!info.HasValue || info.Value.Width <= 0 || info.Value.Height <= 0 ||
                (long)info.Value.Width * info.Value.Height > 4096L * 4096)
                throw new InvalidDataException("Invalid model texture or texture exceeds 16 megapixels.");
            data.Position = 0;
            var decoded = ImageResult.FromStream(data, ColorComponents.RedGreenBlueAlpha);
            return new(decoded.Width, decoded.Height, decoded.Data);
        }
        catch (Exception ex) when (ex.GetType() == typeof(Exception))
        {
            // StbImageSharp signals a decoder failure with System.Exception.
            throw new InvalidDataException($"Cannot decode glTF texture. {ex.Message}", ex);
        }
    }
}
