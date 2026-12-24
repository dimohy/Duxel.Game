using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Duxel.Game.Content;

/// <summary>Reads the PNG files that picture plates consist of: RGB or RGBA with 8 bits per channel, not interlaced. The zlib of the
/// runtime and vector instructions need a fraction of the time of the general decoder.</summary>
internal static class FilmPng
{
    private const uint Header = 0x49484452, Data = 0x49444154, End = 0x49454e44, Transparency = 0x74524e53, Opaque = 0xff000000;

    /// <summary>False when the file is of another kind or damaged. The general decoder then has the last word.</summary>
    public static bool TryRead(ReadOnlySpan<byte> file, int width, int height, Span<uint> pixels)
    {
        if (!file.StartsWith((ReadOnlySpan<byte>)[137, 80, 78, 71, 13, 10, 26, 10]) || pixels.Length != width * height) return false;
        var packed = ArrayPool<byte>.Shared.Rent(file.Length);
        try
        {
            int channels = 0, size = 0;
            for (var rest = file[8..]; rest.Length >= 12;)
            {
                uint length = BinaryPrimitives.ReadUInt32BigEndian(rest), kind = BinaryPrimitives.ReadUInt32BigEndian(rest[4..]);
                if (length > rest.Length - 12) return false;
                var body = rest.Slice(8, (int)length);
                rest = rest[((int)length + 12)..];
                if (kind == End) break;
                if (kind == Transparency) return false;
                if (kind == Header)
                {
                    // Size, depth, color type, compression, filter and interlacing.
                    if (body.Length != 13 || BinaryPrimitives.ReadInt32BigEndian(body) != width || BinaryPrimitives.ReadInt32BigEndian(body[4..]) != height ||
                        body[8] != 8 || body[9] is not (2 or 6) || body[10..13].ContainsAnyExcept((byte)0)) return false;
                    channels = body[9] == 2 ? 3 : 4;
                }
                else if (kind == Data)
                {
                    // One stream is spread over any number of chunks.
                    body.CopyTo(packed.AsSpan(size));
                    size += body.Length;
                }
            }
            return channels != 0 && Unpack(new MemoryStream(packed, 0, size), width, height, channels, pixels);
        }
        catch (Exception error) when (error is InvalidDataException or EndOfStreamException) { return false; }
        finally { ArrayPool<byte>.Shared.Return(packed); }
    }

    private static bool Unpack(Stream packed, int width, int height, int channels, Span<uint> pixels)
    {
        // A line starts with the number of its filter. Several lines at once suit zlib and still fit into the cache.
        int line = width * channels + 1, batch = Math.Max(1, 65536 / line);
        var lines = ArrayPool<byte>.Shared.Rent(batch * line + Vector128<byte>.Count);
        try
        {
            using var stream = new ZLibStream(packed, CompressionMode.Decompress);
            ReadOnlySpan<uint> above = new uint[width];
            for (int y = 0; y < height; y++)
            {
                int place = y % batch;
                if (place == 0) stream.ReadExactly(lines, 0, Math.Min(batch, height - y) * line);
                var row = pixels.Slice(y * width, width);
                if (!Restore(ref lines[place * line], channels, above, row)) return false;
                above = row;
            }
            return true;
        }
        finally { ArrayPool<byte>.Shared.Return(lines); }
    }

    /// <summary>Undo the filter of a line and make each pixel four bytes wide. See https://www.w3.org/TR/png-3/#9Filters</summary>
    private static bool Restore(ref byte line, int channels, ReadOnlySpan<uint> above, Span<uint> row)
    {
        byte filter = line;
        line = ref Unsafe.Add(ref line, 1);
        // An RGB pixel brings a byte of its neighbor along. Its alpha is set at the end.
        uint alpha = channels == 4 ? 0 : Opaque;
        var wide = Vector128.Create(alpha);
        var order = channels == 4 ? Vector128<byte>.Indices : Vector128.Create((byte)0, 1, 2, 2, 3, 4, 5, 5, 6, 7, 8, 8, 9, 10, 11, 11);
        int x = 0;
        switch (filter)
        {
            case 0:
                for (; x + 4 <= row.Length; x += 4) (Four(ref line, x, channels, order).AsUInt32() | wide).CopyTo(row[x..]);
                for (; x < row.Length; x++) row[x] = One(ref line, x, channels).AsUInt32().ToScalar() | alpha;
                return true;
            case 1:
                var last = Vector128<byte>.Zero;
                for (; x + 4 <= row.Length; x += 4)
                {
                    var sum = Four(ref line, x, channels, order);
                    sum += Vector128.ShiftLeft(sum.AsUInt64(), 32).AsByte();
                    // The second pixel now holds the first two. An index of nine gives zero.
                    sum += Vector128.Shuffle(sum.AsUInt32(), Vector128.Create(9u, 9, 1, 1)).AsByte();
                    last = sum + Vector128.Shuffle(last.AsUInt32(), Vector128.Create(3u)).AsByte();
                    (last.AsUInt32() | wide).CopyTo(row[x..]);
                }
                last = Vector128.Shuffle(last.AsUInt32(), Vector128.Create(3u)).AsByte();
                for (; x < row.Length; x++)
                {
                    last += One(ref line, x, channels);
                    row[x] = last.AsUInt32().ToScalar() | alpha;
                }
                return true;
            case 2:
                for (; x + 4 <= row.Length; x += 4)
                    ((Four(ref line, x, channels, order) + Vector128.Create(above[x..]).AsByte()).AsUInt32() | wide).CopyTo(row[x..]);
                for (; x < row.Length; x++) row[x] = (One(ref line, x, channels) + Vector128.CreateScalar(above[x]).AsByte()).AsUInt32().ToScalar() | alpha;
                return true;
            case 3:
                last = Vector128<byte>.Zero;
                for (; x < row.Length; x++)
                {
                    // Half of the sum of left and above, rounded down.
                    var over = Vector128.CreateScalar(above[x]).AsByte();
                    last = One(ref line, x, channels) + (last & over) + (((last ^ over) >>> 1) & Vector128.Create((byte)127));
                    row[x] = last.AsUInt32().ToScalar() | alpha;
                }
                return true;
            case 4:
                var (a, c) = (Vector128<short>.Zero, Vector128<short>.Zero);
                for (; x < row.Length; x++)
                {
                    // The neighbor closest to a + b - c. Left wins over above, and above over the corner.
                    var b = Vector128.WidenLower(Vector128.CreateScalar(above[x]).AsByte()).AsInt16();
                    var (toLeft, toAbove) = (b - c, a - c);
                    var toCorner = Vector128.Abs(toLeft + toAbove);
                    (toLeft, toAbove) = (Vector128.Abs(toLeft), Vector128.Abs(toAbove));
                    var least = Vector128.Min(toCorner, Vector128.Min(toLeft, toAbove));
                    var guess = Vector128.ConditionalSelect(Vector128.Equals(least, toLeft), a,
                        Vector128.ConditionalSelect(Vector128.Equals(least, toAbove), b, c));
                    a = (guess + Vector128.WidenLower(One(ref line, x, channels)).AsInt16()) & Vector128.Create((short)255);
                    c = b;
                    row[x] = Vector128.Narrow(a.AsUInt16(), a.AsUInt16()).AsUInt32().ToScalar() | alpha;
                }
                return true;
            default:
                return false;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> One(ref byte line, int x, int channels) =>
        Vector128.CreateScalar(Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref line, x * channels))).AsByte();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> Four(ref byte line, int x, int channels, Vector128<byte> order) =>
        Vector128.Shuffle(Vector128.LoadUnsafe(ref line, (nuint)(x * channels)), order);
}
