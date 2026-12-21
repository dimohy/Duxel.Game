using System.Text.Json;
using Duxel.Game.Content;

// Offline preparation. Keep the source and any prior output intact, even if validation fails.
internal static class MeshPack
{
    public static int Run(string source, string target)
    {
        var original = File.ReadAllBytes(source);
        var compressed = GltfMeshCompression.PackGlb(original);
        if (compressed.Length >= original.Length)
            throw new InvalidDataException("This asset is smaller without meshopt. Keep the original.");
        using var a = new MemoryStream(original, writable: false);
        using var b = new MemoryStream(compressed, writable: false);
        var reference = GltfModel.Read(a);
        var model = GltfModel.Read(b);
        int samples = Compare(reference, model);
        using (var destination = new FileStream(target, FileMode.CreateNew, FileAccess.Write))
            destination.Write(compressed);
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            originalBytes = original.Length,
            packedBytes = compressed.Length,
            savedPercent = Math.Round(100.0 * (original.Length - compressed.Length) / original.Length, 2),
            parts = model.Parts.Length,
            skins = model.SkinCount,
            clips = model.Clips.Length,
            matchedPoses = samples
        }));
        return 0;
    }

    private static int Compare(GltfModel a, GltfModel b)
    {
        if (a.Parts.Length != b.Parts.Length || a.SkinCount != b.SkinCount ||
            !a.NodeNames.SequenceEqual(b.NodeNames) || !a.Clips.SequenceEqual(b.Clips))
            throw new InvalidDataException("Model layout differs.");
        var left = a.CreatePose();
        var right = b.CreatePose();
        int samples = 0;
        for (int clip = -1; clip < a.Clips.Length; clip++)
        {
            for (int step = 0; step <= (clip == -1 ? 0 : 60); step++)
            {
                float t = clip == -1 ? 0 : a.Clips[clip].Duration * (step / 60f);
                left.Sample(t, clip, false);
                right.Sample(t, clip, false);
                if (!left.NodeTransforms.SequenceEqual(right.NodeTransforms))
                    throw new InvalidDataException("Node transforms differ.");
                for (int i = 0; i < a.SkinCount; i++)
                    if (!left.Palette(i).SequenceEqual(right.Palette(i)))
                        throw new InvalidDataException("Skin matrices differ.");
                for (int i = 0; i < a.Parts.Length; i++)
                {
                    if (samples > 0 && a.Parts[i].MorphTargetCount == 0) continue;
                    var x = left.Geometry(i);
                    var y = right.Geometry(i);
                    if (!x.Vertices.SequenceEqual(y.Vertices) || !x.Indices.SequenceEqual(y.Indices))
                        throw new InvalidDataException("Mesh geometry differs.");
                }
                samples++;
            }
        }
        return samples;
    }
}
