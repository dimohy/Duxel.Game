using System.Numerics;
using System.Runtime.InteropServices;
using Duxel.Core;
using Sdcb.SimdCodecs.Webp;
using SharpGLTF.Schema2;
using StbImageSharp;

namespace Duxel.Game.Content;

public sealed partial class GltfModel
{
    private static bool HasFlag(System.Text.Json.Nodes.JsonNode? extras, string name) =>
        extras is System.Text.Json.Nodes.JsonObject properties &&
        properties[name] is System.Text.Json.Nodes.JsonValue flag && flag.TryGetValue<bool>(out var on) && on;

    private static Part Import(MeshPrimitive primitive, bool skinned,
        Dictionary<(Image, bool Opaque), int> imageIndices, List<UiImageData> images, bool displayColors)
    {
        if (primitive.DrawPrimitiveType is not (PrimitiveType.TRIANGLES or PrimitiveType.TRIANGLE_STRIP or PrimitiveType.TRIANGLE_FAN))
            throw new NotSupportedException("The 3D renderer accepts triangle primitives.");
        var source = primitive.Material;
        if (source?.Alpha == AlphaMode.BLEND)
            throw new NotSupportedException("Use opaque or alpha-tested materials for the depth-writing pass.");
        var color = source?.FindChannel("BaseColor");
        var metal = source?.FindChannel("MetallicRoughness");
        var material = new Material3D(Tint(color?.Color ?? Vector4.One, displayColors),
            Roughness: metal?.GetFactor("RoughnessFactor") ?? 1,
            Metallic: metal?.GetFactor("MetallicFactor") ?? 1,
            AlphaCutoff: source?.Alpha == AlphaMode.MASK ? source.AlphaCutoff : 0,
            Shader: source?.Unlit == true ? UiMeshShader.Unlit : UiMeshShader.Lit)
        {
            Faces = source?.DoubleSided == true ? UiMeshFaces.DoubleSided : UiMeshFaces.Front
        };
        // Blender exports a pure emission surface as a black base plus an emissive factor.
        // Preserve constant self-lit surfaces such as eyes, window panes and instrument lights.
        Vector3 emission = default;
        if (source?.FindChannel("Emissive") is { Texture: null } glow)
        {
            var emit = glow.Color;
            emission = new Vector3(emit.X, emit.Y, emit.Z) * glow.GetFactor("EmissiveStrength");
        }
        if (color?.Texture == null && material.Color is { X: 0, Y: 0, Z: 0 } && emission != Vector3.Zero)
        {
            var rgb = Vector4.Min(Vector4.One, new Vector4(emission, 1));
            material = material with { Color = Tint(rgb with { W = material.Color.W }, displayColors), Shader = UiMeshShader.Unlit };
        }
        var normalMap = displayColors ? source?.FindChannel("Normal") : null;
        var metalMap = displayColors ? metal : null;
        var anisotropy = displayColors ? source?.FindChannel("Anisotropy") : null;
        float strength = anisotropy?.GetFactor("AnisotropyStrength") ?? 0;
        var directionMap = strength > 0 ? anisotropy : null;
        var mapping = color?.Texture != null ? color : normalMap?.Texture != null ? normalMap :
            metalMap?.Texture != null ? metalMap : directionMap ?? metalMap;
        var transform = mapping?.TextureTransform;
        int channel = transform?.TextureCoordinateOverride ?? mapping?.TextureCoordinate ?? 0;
        var positions = primitive.GetVertexAccessor("POSITION")?.AsVector3Array()
            ?? throw new InvalidDataException("glTF primitive has no positions.");
        var normals = primitive.GetVertexAccessor("NORMAL")?.AsVector3Array();
        var uvs = primitive.GetVertexAccessor($"TEXCOORD_{channel}")?.AsVector2Array();
        var colors = primitive.GetVertexAccessor("COLOR_0")?.AsColorArray(1);
        var joints = skinned ? primitive.GetVertexAccessor("JOINTS_0")?.AsVector4Array() : null;
        var weights = skinned ? primitive.GetVertexAccessor("WEIGHTS_0")?.AsVector4Array() : null;
        if (skinned && (joints == null || weights == null || primitive.GetVertexAccessor("JOINTS_1") != null))
            throw new NotSupportedException("Skinned primitives need one set of four joint indices and weights.");

        int ReadMap(MaterialChannel? map, bool opaque)
        {
            if (map is not { } layer || layer.Texture?.PrimaryImage is not { } texture) return -1;
            if (uvs == null) throw new InvalidDataException("Missing texture coordinates.");
            if ((layer.TextureTransform?.TextureCoordinateOverride ?? layer.TextureCoordinate) != channel ||
                (layer.TextureTransform?.Matrix ?? Matrix3x2.Identity) != (transform?.Matrix ?? Matrix3x2.Identity))
                throw new NotSupportedException("Use the same UV mapping for color, normals, metallic-roughness and anisotropy.");
            var key = (texture, opaque);
            if (imageIndices.TryGetValue(key, out int existing)) return existing;
            int index = images.Count;
            var data = Decode(texture);
            // OPAQUE ignores alpha. A MASK material sharing this image needs the original alpha.
            if (opaque)
                for (int i = 3; i < data.RgbaPixels.Length; i += 4) data.RgbaPixels[i] = 255;
            imageIndices.Add(key, index);
            images.Add(data);
            return index;
        }
        int image = ReadMap(color, material.AlphaCutoff == 0);
        int normalImage = ReadMap(normalMap, true);
        int metalImage = ReadMap(metalMap, true);
        if (normalImage >= 0 && normalMap is { } detail)
            material = material with { NormalScale = detail.GetFactor("NormalScale") };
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
            var rgba = colors == null ? Vector4.One : Tint(colors[i], displayColors);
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
        var specular = source?.FindChannel("SpecularColor")?.Color ?? Vector4.One;
        var sheen = source?.FindChannel("SheenColor")?.Color ?? Vector4.Zero;
        return new(-1, -1, new(vertices, CollectionsMarshal.AsSpan(indices)), material, image)
        {
            MaterialName = source?.Name,
            NormalImage = normalImage,
            MetallicRoughnessImage = metalImage,
            Emission = emission,
            SpecularFactor = source?.FindChannel("SpecularFactor")?.GetFactor("SpecularFactor") ?? 1,
            SpecularColor = new(specular.X, specular.Y, specular.Z),
            SheenColor = new(sheen.X, sheen.Y, sheen.Z),
            SheenRoughness = source?.FindChannel("SheenRoughness")?.GetFactor("RoughnessFactor") ?? 0,
            AnisotropyStrength = strength,
            CyclesAnisotropy = strength > 0 && HasFlag(source?.Extras, "duxelCyclesAnisotropy"),
            AnisotropyRotation = anisotropy?.GetFactor("AnisotropyRotation") ?? 0,
            AnisotropyImage = ReadMap(directionMap, true),
            Tangents = directionMap != null ? primitive.GetVertexAccessor("TANGENT")?.AsVector4Array().ToArray() : null,
            Ior = source?.IndexOfRefraction ?? 1.5f,
            Shapes = Targets(primitive, vertices.Length)
        };
    }

    // The film shader works in display space. glTF factors and vertex colors are linear,
    // textures are already sRGB, and alpha is always linear.
    private static Vector4 Tint(Vector4 color, bool display)
    {
        static float Srgb(float v) => v <= .0031308f ? v * 12.92f : 1.055f * MathF.Pow(v, 1 / 2.4f) - .055f;
        return display ? new(Srgb(color.X), Srgb(color.Y), Srgb(color.Z), color.W) : color;
    }

    private static byte Byte(float v) => (byte)MathF.Round(Math.Clamp(v, 0, 1) * 255);

    private static UiImageData Decode(Image image)
    {
        static void ValidateSize(int width, int height)
        {
            if (width <= 0 || height <= 0 || (long)width * height > 4096L * 4096)
                throw new InvalidDataException("Invalid model texture or texture exceeds 16 megapixels.");
        }

        var content = image.Content;
        if (content.IsWebp)
        {
            var bytes = content.Content.Span;
            if (!WebpDecoder.TryReadInfo(bytes, out var header) || header.FrameCount != 1)
                throw new InvalidDataException("Expected a single-frame WebP model texture.");
            ValidateSize(header.Width, header.Height);
            var rgba = new byte[header.Width * header.Height * 4];
            if (!WebpDecoder.TryDecodeTo(bytes, rgba))
                throw new InvalidDataException("Cannot decode WebP model texture.");
            return new(header.Width, header.Height, rgba);
        }

        using var data = new MemoryStream(content.Content.ToArray(), writable: false);
        try
        {
            var info = ImageInfo.FromStream(data);
            ValidateSize(info?.Width ?? 0, info?.Height ?? 0);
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
