using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using Duxel.Game.Content;
using Duxel.GameStudio;

internal static partial class Program
{
    private static void GltfTests()
    {
        var model = WindpostAssets.Courier;
        Check(model.NodeCount == 8 && model.SkinCount == 1 && model.Parts.Length == 1 &&
            model.Parts[0].Geometry.RequiredJoints == 7 && model.Clips[0].Name == "Wingbeat", "glTF default scene, skin and clip");
        Check(model.Parts[0].Geometry.Indices.Length == 786 && model.Parts[0].Material.Metallic == 0 &&
            MathF.Abs(model.Parts[0].Material.Roughness - .9f) < 1e-4f, "glTF triangles, indexed vertex colors and material factors");
        var pose = model.CreatePose();
        var other = model.CreatePose();
        for (int i = 0; i < pose.Palette(0).Length; i++)
            Check(Vector3.Distance(pose.Palette(0)[i].Translation, default) < 1e-5f, $"Inverse bind joint {i}");
        pose.Sample(.3f);
        var wing = Vector3.Transform(new(1.22f, .09f, 0), pose.Palette(0)[1]);
        Check(Vector3.Distance(wing, new(.22f + MathF.Cos(32 * MathF.PI / 180), .09f + MathF.Sin(32 * MathF.PI / 180), 0)) < .0001f,
            "Animated joint rotates around its original shoulder");
        Check(Math.Abs(pose.Palette(0)[2].M12 - MathF.Sin(14 * MathF.PI / 180)) < .0001f &&
            other.Palette(0)[2].M12 == 0, "Parent and feather motion compose, poses are independent");
        pose.Sample(1.5f);
        other.Sample(-.9f);
        Check(Math.Abs(pose.Palette(0)[2].M12 - other.Palette(0)[2].M12) < .0001f, "Looped clip wraps in both directions");
        pose.Sample(50, 0, false);
        Check(Math.Abs(pose.Palette(0)[1].M12 - MathF.Sin(7 * MathF.PI / 180)) < .0001f, "Non-looping clip holds the final key");
        Throws<ArgumentOutOfRangeException>(() => pose.Sample(0, 2), "Reject missing animation index");
        for (int i = 0; i < 64; i++) pose.Sample(i / 60f);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 240; i++) pose.Sample(i / 60f);
        var sampledBytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Check(sampledBytes == 0, $"No managed allocations during 240 wing animation samples (actual {sampledBytes} bytes)");
        using var json = WindpostAssets.OpenCourier();
        var root = JsonNode.Parse(json)!;
        var buffer = root["buffers"]![0]!;
        var bytes = Convert.FromBase64String(buffer["uri"]!.GetValue<string>().Split(',')[1]);
        buffer["uri"] = "wing.bin";
        MemoryStream Text() => new(Encoding.UTF8.GetBytes(root.ToJsonString()));
        using (var noResource = Text())
            Throws<InvalidDataException>(() => GltfModel.Read(noResource), "Sidecars require a resolver");
        using (var sidecar = Text())
            Check(GltfModel.Read(sidecar, uri => uri == "wing.bin" ? bytes : throw new InvalidDataException()).Parts.Length == 1,
                "glTF external binary resolved once");
        buffer.AsObject().Remove("uri");
        var binaryModel = PackGlb(root, bytes);
        using var glb = new MemoryStream(binaryModel);
        var packed = GltfModel.Read(glb);
        Check(packed.Parts[0].Geometry.Vertices.SequenceEqual(model.Parts[0].Geometry.Vertices) &&
            packed.Parts[0].Geometry.Indices.SequenceEqual(model.Parts[0].Geometry.Indices), "GLB and embedded glTF import identical geometry");
        CompressedGlbTests(binaryModel, packed);
        GltfTextureTests();
        GltfShapeTests();
    }

    private static byte[] PackGlb(JsonNode root, byte[] bytes)
    {
        using var glb = new MemoryStream();
        using (var binary = new BinaryWriter(glb, Encoding.UTF8, true))
        {
            var text = Encoding.UTF8.GetBytes(root.ToJsonString());
            int aligned = (text.Length + 3) & ~3;
            binary.Write(0x46546C67);
            binary.Write(2);
            int binLength = (bytes.Length + 3) & ~3;
            binary.Write(28 + aligned + binLength);
            binary.Write(aligned);
            binary.Write(0x4E4F534A);
            binary.Write(text);
            for (int i = text.Length; i < aligned; i++) binary.Write((byte)32);
            binary.Write(binLength);
            binary.Write(0x004E4942);
            binary.Write(bytes);
            for (int i = bytes.Length; i < binLength; i++) binary.Write((byte)0);
        }
        return glb.ToArray();
    }

    private static void CompressedGlbTests(byte[] source, GltfModel original)
    {
        var packed = GltfMeshCompression.PackGlb(source);
        Check(packed.Length < source.Length, "Lossless meshopt reduces the animated courier GLB");
        using var stream = new MemoryStream(packed, writable: false);
        var copy = GltfModel.Read(stream);
        using var restored = new MemoryStream(GltfMeshCompression.UnpackGlb(packed));
        var expanded = GltfModel.Read(restored);
        using var nonSeek = new ModelStream(packed);
        var sequential = GltfModel.Read(nonSeek);
        foreach (var model in new[] { copy, expanded, sequential })
        {
            Check(model.Parts[0].Geometry.Vertices.SequenceEqual(original.Parts[0].Geometry.Vertices) &&
                model.Parts[0].Geometry.Indices.SequenceEqual(original.Parts[0].Geometry.Indices) &&
                model.Clips.SequenceEqual(original.Clips), "Compressed GLB retains vertex data, indices and clip timing");
            var a = original.CreatePose();
            var b = model.CreatePose();
            for (int i = 0; i < 60; i++)
            {
                a.Sample(i / 30f);
                b.Sample(i / 30f);
                if (!a.Palette(0).SequenceEqual(b.Palette(0)) || !a.NodeTransforms.SequenceEqual(b.NodeTransforms))
                    throw new InvalidOperationException("Meshopt pose mismatch.");
            }
            Check(true, "All joint and node transforms match across 60 animation samples");
        }

        Throws<InvalidDataException>(() => GltfMeshCompression.PackGlb(packed), "No double compression");
        Throws<InvalidDataException>(() => GltfMeshCompression.UnpackGlb(packed.AsSpan(0, packed.Length - 1)),
            "Truncated compressed model rejected");
        int length = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(packed.AsSpan(12));
        var json = JsonNode.Parse(packed.AsSpan(20, length))!;
        var compressed = json["bufferViews"]!.AsArray().Select(n => n!["extensions"]?["EXT_meshopt_compression"]).First(n => n != null)!;
        int offset = compressed["byteOffset"]!.GetValue<int>();
        packed[28 + length + offset] = 0xff;
        Throws<InvalidDataException>(() => GltfMeshCompression.UnpackGlb(packed), "Bad meshopt stream marker rejected");
    }

    private sealed class ModelStream(byte[] data) : MemoryStream(data, writable: false)
    {
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    }

    private static void GltfTextureTests()
    {
        const string triangle = """
            {
              "asset": { "version": "2.0" },
              "scene": 0, "scenes": [{"nodes":[0]}], "nodes": [{"mesh":0}],
              "meshes": [{"primitives":[
                {"attributes":{"POSITION":0, "TEXCOORD_0":1}, "material":0},
                {"attributes":{"POSITION":0, "TEXCOORD_0":1}, "material":1}
              ]}],
              "materials": [
                {"pbrMetallicRoughness":{"baseColorTexture":{"index":0}}},
                {"alphaMode":"MASK","alphaCutoff":0.75,"pbrMetallicRoughness":{"baseColorTexture":{"index":0}}}
              ],
              "textures": [{"source":0}], "images": [{"uri":"leaf.png"}],
              "buffers": [{"byteLength":60,"uri":"triangle.bin"}],
              "bufferViews": [{"buffer":0,"byteLength":36},{"buffer":0,"byteOffset":36,"byteLength":24}],
              "accessors": [
                {"bufferView":0,"componentType":5126,"count":3,"type":"VEC3","min":[0,0,0],"max":[1,1,0]},
                {"bufferView":1,"componentType":5126,"count":3,"type":"VEC2"}
              ]
            }
            """;
        float[] positionsAndUv = [0,0,0, 1,0,0, 0,1,0, 0,0, 1,0, 0,1];
        byte[] Resolve(string path) => path switch
        {
            "triangle.bin" => System.Runtime.InteropServices.MemoryMarshal.AsBytes(positionsAndUv.AsSpan()).ToArray(),
            "leaf.png" => Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAABHNCSVQICAgIfAhkiAAAAA1JREFUCJljeGCg0AAABNUBsTmap/UAAAAASUVORK5CYII="),
            _ => throw new InvalidDataException(path)
        };
        using var source = new MemoryStream(Encoding.UTF8.GetBytes(triangle));
        var model = GltfModel.Read(source, Resolve);
        var opaque = model.Parts[0];
        var mask = model.Parts[1];
        Check(opaque.Material.AlphaCutoff == 0 && mask.Material.AlphaCutoff == .75f &&
            model.Images[opaque.Image].RgbaPixels.AsSpan().SequenceEqual(new byte[] {224, 48, 32, 255}) &&
            model.Images[mask.Image].RgbaPixels.AsSpan().SequenceEqual(new byte[] {224, 48, 32, 128}),
            "One external PNG can supply both opaque and masked materials");
        // Independent libwebp fixtures: a 4x4 solid RGBA (224, 48, 32, 128) in VP8L and VP8 + ALPH.
        var lossless = Convert.FromBase64String("UklGRh4AAABXRUJQVlA4TBEAAAAvA8AAEAdQmIIXpICBiOh/AAA=");
        var lossy = Convert.FromBase64String("UklGRl4AAABXRUJQVlA4WAoAAAAQAAAAAwAAAwAAQUxQSAoAAAABB1DAiAhERP8DVlA4IC4AAADQAQCdASoEAAQAAgA0JaACdLoB+AADsAD+7L2P/Cr43IWt//bQ/sHHsHH68AAA");
        GltfModel Webp(byte[] bytes, bool embedded = false)
        {
            var json = JsonNode.Parse(triangle)!;
            json["extensionsUsed"] = new JsonArray("EXT_texture_webp");
            json["extensionsRequired"] = new JsonArray("EXT_texture_webp");
            json["textures"]![0] = JsonNode.Parse("""{"extensions":{"EXT_texture_webp":{"source":0}}}""");
            if (embedded)
            {
                var mesh = Resolve("triangle.bin");
                json["buffers"]![0] = new JsonObject { ["byteLength"] = mesh.Length + bytes.Length };
                var views = json["bufferViews"]!.AsArray();
                json["images"]![0] = new JsonObject { ["mimeType"] = "image/webp", ["bufferView"] = views.Count };
                views.Add(new JsonObject { ["buffer"] = 0, ["byteOffset"] = mesh.Length, ["byteLength"] = bytes.Length });
                using var glb = new MemoryStream(PackGlb(json, [.. mesh, .. bytes]));
                return GltfModel.Read(glb, null, displayColors: true);
            }
            json["images"]![0]!["uri"] = "leaf.webp";
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json.ToJsonString()));
            return GltfModel.Read(stream, path => path == "leaf.webp" ? bytes : Resolve(path));
        }
        var webp = Webp(lossless);
        var cutout = webp.Images[webp.Parts[1].Image];
        Check(cutout is { Width: 4, Height: 4 } &&
            cutout.RgbaPixels.Chunk(4).All(p => p is [224, 48, 32, 128]) &&
            webp.Images[webp.Parts[0].Image].RgbaPixels[3] == 255, "Preserve WebP alpha only on masked materials");
        var embedded = Webp(lossless, embedded: true);
        Check(embedded.Images[embedded.Parts[1].Image].RgbaPixels.AsSpan().SequenceEqual(cutout.RgbaPixels),
            "Read the same WebP pixels from a GLB buffer view and an external glTF texture");
        var photo = Webp(lossy);
        var pixel = photo.Images[photo.Parts[1].Image].RgbaPixels;
        Check(pixel[0] is >= 218 and <= 230 && pixel[1] is >= 42 and <= 54 &&
            pixel[2] is >= 26 and <= 38 && pixel[3] == 128, "Decode lossy WebP with an alpha plane");
        Throws<InvalidDataException>(() => Webp(lossless[..25]), "Reject truncated WebP textures");
        var oversized = lossless.ToArray();
        // VP8L stores width-1 and height-1 in consecutive 14-bit fields.
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(oversized.AsSpan(21), 4096 | (4095 << 14));
        Throws<InvalidDataException>(() => Webp(oversized), "Reject WebP above the model texture pixel limit");
        using var jpeg = new MemoryStream(Encoding.UTF8.GetBytes(triangle.Replace("leaf.png", "leaf.jpg")));
        var jpg = GltfModel.Read(jpeg, path => path == "leaf.jpg" ? Convert.FromBase64String(
            "/9j//gAQTGF2YzYyLjI4LjEwMgD/2wBDAAgEBAQEBAUFBQUFBQYGBgYGBgYGBgYGBgYHBwcICAgHBwcGBgcHCAgICAkJCQgICAgJCQoKCgwMCwsODg4RERT/xABNAAEBAAAAAAAAAAAAAAAAAAAABQEBAQEAAAAAAAAAAAAAAAAAAAYHEAEAAAAAAAAAAAAAAAAAAAAAEQEAAAAAAAAAAAAAAAAAAAAA/8AAEQgABAAEAwESAAISAAMSAP/aAAwDAQACEQMRAD8AhCZGsj//2Q==") : Resolve(path));
        Check(jpg.Images[0] is { Width: 4, Height: 4 } && jpg.Images[0].RgbaPixels[3] == 255, "Decode JPEG model textures");
        Check(mask.Geometry.Vertices[2].UV == Vector2.UnitY && mask.Geometry.Vertices[1].Normal == Vector3.UnitZ,
            "Import UVs and generate missing triangle normals");
        using var mapped = new MemoryStream(Encoding.UTF8.GetBytes(triangle.Replace("\"pbrMetallicRoughness\":",
            "\"normalTexture\":{\"index\":0,\"scale\":0.65},\"pbrMetallicRoughness\":")));
        var film = GltfModel.Read(mapped, Resolve, displayColors: true);
        Check(film.Parts[1].NormalImage == film.Parts[0].Image && film.Parts[1].Material.NormalScale == .65f,
            "Reuse opaque normal pixels and preserve the glTF relief scale.");
        using var broken = new MemoryStream(Encoding.UTF8.GetBytes("{ invalid glTF"));
        Throws<InvalidDataException>(() => GltfModel.Read(broken), "Report malformed models as a content error");
        using var blend = new MemoryStream(Encoding.UTF8.GetBytes(triangle.Replace("\"MASK\",\"alphaCutoff\":0.75", "\"BLEND\"")));
        Throws<NotSupportedException>(() => GltfModel.Read(blend, Resolve), "Reject order-dependent blend materials");
    }
}
