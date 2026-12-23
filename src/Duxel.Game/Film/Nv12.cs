using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Duxel.Game;

/// <summary>BT.709 limited-range Y' (16..235), followed by interleaved Cb/Cr (16..240) averaged over 2x2 pixels.</summary>
internal static class Nv12
{
    private const int Block = 16;

    /// <summary>Both dimensions must be even. Alpha is ignored.</summary>
    internal static void Convert(ReadOnlySpan<byte> rgba, Span<byte> nv12, int width, int height)
    {
        int size = width * height;
        for (int y = 0; y < height; y += 2)
        {
            int start = y * width, uv = size + start / 2, x = 0;
            if (Vector128.IsHardwareAccelerated && width >= Block)
                x = ConvertBlocks(MemoryMarshal.Cast<byte, uint>(rgba.Slice(start * 4, width * 8)),
                    nv12.Slice(start, width * 2), nv12.Slice(uv, width), width);
            for (; x < width; x += 2) ConvertPair(rgba, nv12, start + x, width, uv + x);
        }
    }

    private static void ConvertPair(ReadOnlySpan<byte> rgba, Span<byte> nv12, int start, int width, int uv)
    {
        int r = 0, g = 0, b = 0;
        for (int row = 0; row < 2; ++row)
        {
            int top = start + row * width;
            for (int j = top; j < top + 2; ++j)
            {
                int i = j * 4;
                int red = rgba[i], green = rgba[i + 1], blue = rgba[i + 2];
                nv12[j] = (byte)(16 + ((11966 * red + 40254 * green + 4064 * blue + 32768) >> 16));
                r += red;
                g += green;
                b += blue;
            }
        }
        nv12[uv] = (byte)(128 + ((-6596 * r - 22189 * g + 28785 * b + 131072) >> 18));
        nv12[uv + 1] = (byte)(128 + ((28785 * r - 26145 * g - 2640 * b + 131072) >> 18));
    }

    // The integer formulas of ConvertPair in 32-bit lanes, so the bytes are identical.
    // Returns the number of columns converted in both rows.
    private static int ConvertBlocks(ReadOnlySpan<uint> pixels, Span<byte> luma, Span<byte> chroma, int width)
    {
        const int half = Block / 2;
        int x = 0;
        for (; x <= width - Block; x += Block)
        {
            var left = Convert8(pixels, x, width, out var upperLeft, out var lowerLeft);
            var right = Convert8(pixels, x + half, width, out var upperRight, out var lowerRight);
            var upper = Vector256.Narrow(upperLeft, upperRight);
            var lower = Vector256.Narrow(lowerLeft, lowerRight);
            var rows = Vector256.Narrow(upper, lower);
            rows.GetLower().CopyTo(luma[x..]);
            rows.GetUpper().CopyTo(luma[(width + x)..]);
            var pairs = Vector256.Narrow(left, right);
            Vector128.Narrow(pairs.GetLower(), pairs.GetUpper()).AsByte().CopyTo(chroma[x..]);
        }
        return x;
    }

    // Convert eight columns of two rows. The result holds one Cb | Cr << 8 value per 64-bit lane.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<ulong> Convert8(ReadOnlySpan<uint> pixels, int x, int width,
        out Vector256<uint> upper, out Vector256<uint> lower)
    {
        var (r0, g0, b0) = Split(Vector256.Create(pixels[x..]));
        var (r1, g1, b1) = Split(Vector256.Create(pixels[(width + x)..]));
        upper = Luma(r0, g0, b0);
        lower = Luma(r1, g1, b1);
        var r = Pairs(r0 + r1);
        var g = Pairs(g0 + g1);
        var b = Pairs(b0 + b1);
        var round = Vector256.Create(131072);
        var center = Vector256.Create(128);
        // Only the low half of each 64-bit lane is a pair sum. The masks discard the other half.
        var cb = center + Vector256.ShiftRightArithmetic(b * 28785 - r * 6596 - g * 22189 + round, 18);
        var cr = center + Vector256.ShiftRightArithmetic(r * 28785 - g * 26145 - b * 2640 + round, 18);
        var mask = Vector256.Create(255UL);
        return (cb.AsUInt64() & mask) | Vector256.ShiftLeft(cr.AsUInt64() & mask, 8);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static (Vector256<int> R, Vector256<int> G, Vector256<int> B) Split(Vector256<uint> rgba)
    {
        var mask = Vector256.Create(255U);
        return ((rgba & mask).AsInt32(), (Vector256.ShiftRightLogical(rgba, 8) & mask).AsInt32(),
            (Vector256.ShiftRightLogical(rgba, 16) & mask).AsInt32());
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<uint> Luma(Vector256<int> r, Vector256<int> g, Vector256<int> b) =>
        (Vector256.Create(16) + Vector256.ShiftRightArithmetic(
            r * 11966 + g * 40254 + b * 4064 + Vector256.Create(32768), 16)).AsUInt32();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<int> Pairs(Vector256<int> sums) =>
        sums + Vector256.ShiftRightLogical(sums.AsUInt64(), 32).AsInt32();
}
