using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace Duxel.Game;

/// <summary>Emit the exact files in a packaged game as independently hashed Brotli blocks and one signed index.</summary>
public static class GameUpdateBundle
{
    public static GameRelease Publish(string app, string zip, string destination, ECDsa signingKey)
    {
        using var archive = ZipFile.OpenRead(zip);
        var entry = archive.GetEntry(app + "/" + GameRelease.Asset);
        if (entry == null || entry.Length > 16384) throw new InvalidDataException("Missing or oversized release.json.");
        byte[] metadata = new byte[entry.Length];
        using (var source = entry.Open()) source.ReadExactly(metadata);
        var release = GameRelease.Parse(metadata);
        using var verifier = release.OpenVerifier();
        if (!verifier.ExportSubjectPublicKeyInfo().AsSpan().SequenceEqual(signingKey.ExportSubjectPublicKeyInfo()))
            throw new InvalidDataException("The signer does not match the compiled game's update key.");
        if (Directory.Exists(destination)) throw new IOException("Choose a fresh update directory.");
        string folder = Directory.CreateDirectory(Path.Combine(destination, "blocks")).FullName;
        List<ReleaseFile> files = [];
        byte[] buffer = new byte[ReleaseIndex.BlockSize];
        foreach (var file in archive.Entries.OrderBy(e => e.FullName, StringComparer.Ordinal))
        {
            if (!file.FullName.StartsWith(app + "/", StringComparison.Ordinal) || file.Length > 512L * ReleaseIndex.BlockSize)
                throw new InvalidDataException("Invalid application folder or file size.");
            string path = file.FullName[(app.Length + 1)..];
            using var input = file.Open();
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            List<string> blocks = [];
            for (long offset = 0; offset < file.Length; offset += buffer.Length)
            {
                var chunk = buffer.AsSpan(0, (int)Math.Min(buffer.Length, file.Length - offset));
                input.ReadExactly(chunk);
                hash.AppendData(chunk);
                string digest = ReleaseIndex.Hash(chunk);
                blocks.Add(digest);
                string target = Path.Combine(folder, digest + ".br");
                if (File.Exists(target)) continue;
                using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write);
                using var encoder = new BrotliStream(output, CompressionLevel.Optimal);
                encoder.Write(chunk);
            }
            if (input.ReadByte() != -1) throw new InvalidDataException("Inconsistent ZIP length.");
            files.Add(new(path, file.Length, Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant(), blocks.ToArray()));
        }
        var index = new ReleaseIndex(1, app, ReleaseIndex.PlatformName, release.Version, files.ToArray());
        index.Validate(app);
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(index, GameReleaseJson.Default.ReleaseIndex);
        byte[] signature = signingKey.SignData(body, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        byte[] signed = [.. signature, .. body];
        _ = ReleaseIndex.Verify(app, verifier, signed);
        File.WriteAllBytes(Path.Combine(destination, ReleaseIndex.Current), signed);
        return release;
    }
}
