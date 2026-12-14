using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Duxel.Game;

/// <summary>Compiled from Assets/release.json. Only a Windows x64 native player checks the optional feed.</summary>
public sealed record GameRelease(string Version, string? Feed = null, string? PublicKey = null)
{
    public const string Asset = "Assets/release.json";
    public static GameRelease Parse(ReadOnlySpan<byte> bytes)
    {
        if (bytes.StartsWith("\uFEFF"u8)) bytes = bytes[3..];
        var release = JsonSerializer.Deserialize(bytes, GameReleaseJson.Default.GameRelease)
            ?? throw new InvalidDataException("Missing release configuration.");
        _ = Number(release.Version);
        if (release.Feed != null || release.PublicKey != null)
        {
            if (!Uri.TryCreate(release.Feed, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
                uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
                !uri.AbsolutePath.EndsWith('/') || string.IsNullOrEmpty(release.PublicKey))
                throw new InvalidDataException("Supply an HTTPS directory and a public P-256 key for game updates.");
            using var key = release.OpenVerifier();
        }
        return release;
    }

    internal static System.Version Number(string name)
    {
        if (!System.Version.TryParse(name, out var version) || version.Build < 0 || version.Revision >= 0 ||
            version.Major > 65534 || version.Minor > 65534 || version.Build > 65534 || version.ToString() != name)
            throw new InvalidDataException("Use a numeric major.minor.patch game version.");
        return version;
    }

    internal ECDsa OpenVerifier()
    {
        var key = ECDsa.Create();
        try
        {
            byte[] bytes = Convert.FromBase64String(PublicKey ?? throw new InvalidDataException("Missing update key."));
            key.ImportSubjectPublicKeyInfo(bytes, out int read);
            if (read != bytes.Length || key.ExportParameters(false).Curve.Oid.Value != ECCurve.NamedCurves.nistP256.Oid.Value)
                throw new InvalidDataException("Expected one public P-256 key.");
            return key;
        }
        catch { key.Dispose(); throw; }
    }
}

internal sealed record ReleaseFile(string Path, long Length, string Digest, string[] Blocks);
internal sealed record ReleaseIndex(int Format, string Application, string Platform, string Version, ReleaseFile[] Files)
{
    internal const int BlockSize = 1024 * 1024, MaximumBytes = 1 << 20, SignatureSize = 64;
    internal const string PlatformName = "win-x64", Current = "current.dgu";
    internal static string Hash(ReadOnlySpan<byte> bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    internal void Validate(string app)
    {
        if (Format != 1 || Platform != PlatformName || Application != app || !SafeName(app) ||
            Files is not { Length: > 0 and <= 2048 })
            throw new InvalidDataException("Wrong update format, game or platform.");
        _ = GameRelease.Number(Version);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        foreach (var item in Files)
        {
            if (item == null || string.IsNullOrEmpty(item.Path) || item.Path.Length > 220 ||
                item.Path.Split('/').Any(part => !SafeName(part)) || !seen.Add(item.Path) ||
                item.Length is < 0 or > 512L * BlockSize || (total += item.Length) > 1024L * BlockSize ||
                item.Blocks == null || item.Blocks.Length != (item.Length + BlockSize - 1) / BlockSize ||
                !IsHash(item.Digest) || item.Blocks.Any(hash => !IsHash(hash)))
                throw new InvalidDataException("Invalid update file or digest.");
        }
        if (!seen.Contains(app + ".exe") || !seen.Contains(GameRelease.Asset))
            throw new InvalidDataException("Incomplete game update.");
    }

    private static bool SafeName(string name)
    {
        if (string.IsNullOrEmpty(name) || name.EndsWith('.') || name.EndsWith(' ') ||
            name.Any(c => !char.IsLetterOrDigit(c) && c is not ('.' or '-' or '_' or ' '))) return false;
        string stem = name.Split('.')[0].TrimEnd().ToUpperInvariant();
        return stem is not ("AUX" or "PRN" or "CON" or "NUL" or ['C','O','M', >= '0' and <= '9'] or ['L','P','T', >= '0' and <= '9']);
    }

    internal static bool IsHash(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigitLower);

    internal static ReleaseIndex Verify(string app, ECDsa verifier, ReadOnlySpan<byte> signed)
    {
        if (signed.Length is <= SignatureSize or > MaximumBytes || !verifier.VerifyData(signed[SignatureSize..],
            signed[..SignatureSize], HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
            throw new InvalidDataException("Invalid game update signature.");
        var index = JsonSerializer.Deserialize(signed[SignatureSize..], GameReleaseJson.Default.ReleaseIndex)
            ?? throw new InvalidDataException("Missing game update index.");
        index.Validate(app);
        return index;
    }
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
[JsonSerializable(typeof(GameRelease))]
[JsonSerializable(typeof(ReleaseIndex))]
internal partial class GameReleaseJson : JsonSerializerContext;
