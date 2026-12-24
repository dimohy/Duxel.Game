using System.Buffers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Duxel.Core;
using StbImageSharp;

namespace Duxel.Game.Content;

/// <summary>Zero-based index in the plate, verified file digest and decoded pixel digest.</summary>
public sealed record FilmPlateFrame(int Index, string PngSha256, string RgbaSha256);

/// <summary>A content-addressed PNG sequence. Keep the small descriptor with editable sources.
/// Place the numbered frames (000001.png onward) in a directory named Key(descriptor) under
/// the project's plate root. The descriptor never supplies a path to the host.</summary>
public static class FilmPlate
{
    public const int MaxFrames = 16384;
    public const long MaxBytes = 32L << 30;
    public const int MaxDescriptor = 2 << 20;
    private sealed record Index(int Version, int Width, int Height, int FrameRate, string[] Hashes)
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Dictionary<string, FilmPanelKey[]>? Anchors { get; init; }
    }

    private static void Validate(IReadOnlyDictionary<string, FilmPanelKey[]>? anchors, int frames)
    {
        if (anchors == null) return;
        if (anchors.Count is < 1 or > 8) throw new InvalidDataException("Use one to eight display tracks per plate.");
        foreach (var (name, keys) in anchors)
        {
            if (name.Length is < 1 or > 64 || name.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_')) ||
                keys == null || keys.Length < 1 || keys.Length > frames)
                throw new InvalidDataException("Invalid plate anchor name or length.");
            int previous = -1;
            foreach (var point in keys)
            {
                if (point == null) throw new InvalidDataException("A plate anchor sample is missing.");
                point.QuadAt(previous, frames);
                previous = point.Frame;
            }
        }
    }

    public static Dictionary<string, FilmPanelKey[]> ParseAnchors(ReadOnlySpan<byte> json, int frames)
    {
        if (json.Length > MaxDescriptor) throw new InvalidDataException("Oversized plate anchors.");
        var anchors = JsonSerializer.Deserialize<Dictionary<string, FilmPanelKey[]>>(json, FilmProject.Json)
            ?? throw new InvalidDataException("Missing plate anchors.");
        Validate(anchors, frames);
        return anchors;
    }

    public static string Key(ReadOnlySpan<byte> descriptor) => Convert.ToHexStringLower(SHA256.HashData(descriptor));

    /// <summary>Validate the Blender output and generate a deterministic descriptor, one file at a time.</summary>
    public static byte[] Describe(string directory, FilmFormat format, CancellationToken token = default) =>
        Describe(directory, format, token, null);

    public static byte[] Describe(string directory, FilmFormat format, CancellationToken token,
        IReadOnlyDictionary<string, FilmPanelKey[]>? anchors)
    {
        ArgumentNullException.ThrowIfNull(format);
        Validate(anchors, format.Frames);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(format.Frames, MaxFrames);
        directory = Path.GetFullPath(directory);
        RejectLink(directory);
        var hashes = new string[format.Frames];
        long bytes = 0;
        for (int i = 0; i < hashes.Length; ++i)
        {
            token.ThrowIfCancellationRequested();
            using var file = Open(FramePath(directory, i));
            bytes = checked(bytes + file.Length);
            if (bytes > MaxBytes) throw new InvalidDataException("Plate byte limit exceeded.");
            ValidatePng(file, format);
            file.Position = 0;
            hashes[i] = Convert.ToHexStringLower(SHA256.HashData(file));
        }
        if (Directory.EnumerateFileSystemEntries(directory).Take(hashes.Length + 1).Count() != hashes.Length)
            throw new InvalidDataException("Unexpected files in plate directory.");
        var index = new Index(anchors == null ? 1 : 2, format.Width, format.Height, format.FrameRate, hashes)
        {
            Anchors = anchors?.OrderBy(kv => kv.Key, StringComparer.Ordinal).ToDictionary()
        };
        var bytesOut = JsonSerializer.SerializeToUtf8Bytes(index, FilmProject.Json);
        if (bytesOut.Length > MaxDescriptor) throw new InvalidDataException("Oversized plate descriptor.");
        return bytesOut;
    }

    /// <summary>Read the stored frame size, frame rate and count without opening frame files.</summary>
    public static FilmFormat ReadFormat(ReadOnlySpan<byte> descriptor)
    {
        var index = ReadIndex(descriptor);
        return new(index.Width, index.Height, index.FrameRate, index.Hashes.Length);
    }

    /// <summary>Check the declared crop, duration and output size before decoding any frame.
    /// Each frame file is still checked against the descriptor when it is read.</summary>
    public static void ValidateShot(FilmScene shot, FilmFormat source, FilmFormat target, bool allowProxyPlates = false)
    {
        ArgumentNullException.ThrowIfNull(shot);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        if (shot.Start < 0 || shot.End <= shot.Start || shot.End > target.Frames || shot.FirstImage < 0)
            throw new InvalidDataException($"Invalid frame range in {shot.Name}.");
        long required = (long)shot.FirstImage + shot.End - shot.Start;
        if (required > source.Frames)
            throw new InvalidDataException($"{shot.Name} needs {required} frames including its offset. The plate contains {source.Frames}.");
        if (source.FrameRate != target.FrameRate)
            throw new InvalidDataException($"{shot.Name} is {source.FrameRate} fps. Expected {target.FrameRate} fps.");
        if (source.Width == target.Width && source.Height == target.Height) return;
        bool smaller = source.Width < target.Width && source.Height < target.Height &&
            (long)source.Width * target.Height == (long)source.Height * target.Width;
        if (!allowProxyPlates || !smaller)
            throw new InvalidDataException($"{shot.Name} is {source.Width}x{source.Height}. Expected {target.Width}x{target.Height}." +
                (smaller ? " Use allowProxyPlates for a preview or bake at the target size." : ""));
    }

    /// <summary>Verify a range of baked frames and hash the same unscaled pixels used for playback.
    /// A transparent source is composited over the supplied background. No project code is run.</summary>
    public static FilmPlateFrame[] Probe(string root, ReadOnlySpan<byte> descriptor, int first, int count,
        UiColor background, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        var index = ReadIndex(descriptor);
        if (first < 0 || count <= 0 || count > index.Hashes.Length || first > index.Hashes.Length - count)
            throw new ArgumentOutOfRangeException(nameof(count), "Use a non-empty range within the plate.");
        root = Path.GetFullPath(root);
        RejectLink(root);
        string folder = Path.Join(root, Key(descriptor));
        RejectLink(folder);
        var source = new FilmFormat(index.Width, index.Height, index.FrameRate, index.Hashes.Length);
        var frames = new FilmPlateFrame[count];
        var pixels = new byte[index.Width * index.Height * 4];
        for (int n = 0; n < count; n++)
        {
            cancellation.ThrowIfCancellationRequested();
            int i = first + n;
            using (var stream = Open(FramePath(folder, i))) ValidatePng(stream, source);
            FilmSequence.Decode(FramePath(folder, i), index.Hashes[i], source, background, pixels);
            frames[n] = new(i, index.Hashes[i], Convert.ToHexString(SHA256.HashData(pixels)));
        }
        return frames;
    }

    private static Index ReadIndex(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length > MaxDescriptor) throw new InvalidDataException("Oversized plate descriptor.");
        var index = JsonSerializer.Deserialize<Index>(bytes, FilmProject.Json);
        if (index is not { Hashes.Length: > 0 and <= MaxFrames } || index.Version != (index.Anchors == null ? 1 : 2) ||
            index.Width <= 0 || index.Height <= 0 || index.FrameRate is < 1 or > 240 ||
            (long)index.Width * index.Height > Array.MaxLength / 4 ||
            index.Hashes.Any(h => h is not { Length: 64 } || !h.All(char.IsAsciiHexDigitLower)))
            throw new InvalidDataException("Invalid plate or incompatible dimensions or frame rate.");
        Validate(index.Anchors, index.Hashes.Length);
        return index;
    }

    internal static (string Folder, string[] Hashes, IReadOnlyDictionary<string, FilmPanelKey[]>? Anchors, FilmFormat Source)
        Resolve(string root, string descriptor, FilmScene shot, FilmFormat format, bool allowProxyPlates)
    {
        RejectLink(root);
        using var stream = Open(descriptor);
        if (stream.Length > MaxDescriptor) throw new InvalidDataException("Oversized plate descriptor.");
        var bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        var index = ReadIndex(bytes);
        var source = new FilmFormat(index.Width, index.Height, index.FrameRate, index.Hashes.Length, format.TickRate);
        ValidateShot(shot, source, format, allowProxyPlates);
        if (source.Width != format.Width)
        {
            // Only positions captured in the plate's pixel space need to follow its scale.
            // Explicit panel keys, diagrams and type are already in destination coordinates.
            if (index.Anchors != null)
            {
                double scale = (double)format.Width / index.Width;
                foreach (var track in index.Anchors.Values)
                    foreach (var point in track)
                        for (int i = 0; i < point.Corners.Length; i++)
                            point.Corners[i] = (float)(point.Corners[i] * scale);
                Validate(index.Anchors, index.Hashes.Length);
            }
        }
        string folder = Path.Join(root, Key(bytes));
        RejectLink(folder);
        return (folder, index.Hashes, index.Anchors, source);
    }

    internal static string FramePath(string folder, int index) =>
        Path.Join(folder, FormattableString.Invariant($"{index + 1:D6}.png"));

    private static void RejectLink(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Plate links and junctions are not supported.");
    }

    internal static FileStream Open(string path)
    {
        RejectLink(path);
        return File.OpenRead(path);
    }

    /// <summary>Read a frame and check it against its hash. Return the array to the shared pool.</summary>
    internal static (byte[] File, int Length) Read(string path, string? hash)
    {
        if (hash != null) RejectLink(Path.GetDirectoryName(path)!);
        using var stream = Open(path);
        if (stream.Length > Array.MaxLength) throw new InvalidDataException($"Plate frame is too large: {Path.GetFileName(path)}.");
        int length = (int)stream.Length;
        var file = ArrayPool<byte>.Shared.Rent(length);
        try
        {
            stream.ReadExactly(file, 0, length);
            if (hash != null && Convert.ToHexStringLower(SHA256.HashData(file.AsSpan(0, length))) != hash)
                throw new InvalidDataException($"Plate frame has changed: {Path.GetFileName(path)}.");
            return (file, length);
        }
        catch
        {
            ArrayPool<byte>.Shared.Return(file);
            throw;
        }
    }

    internal static void ValidatePng(FileStream stream, FilmFormat format)
    {
        Span<byte> signature = stackalloc byte[8];
        stream.ReadAtLeast(signature, 8, throwOnEndOfStream: false);
        stream.Position = 0;
        ReadOnlySpan<byte> png = [137, 80, 78, 71, 13, 10, 26, 10];
        if (!signature.SequenceEqual(png) || ImageInfo.FromStream(stream) is not { BitsPerChannel: 8 } info ||
            info.Width != format.Width || info.Height != format.Height)
            throw new InvalidDataException($"Expected an 8-bit {format.Width}x{format.Height} PNG at '{stream.Name}'.");
    }
}
