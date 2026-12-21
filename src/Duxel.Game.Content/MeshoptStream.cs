using System.Buffers.Binary;

namespace Duxel.Game.Content;

// EXT_meshopt_compression, attribute stream v0 and order-preserving index sequence v1.
// Only lossless transforms are used. Every group is bounded by its own buffer view.
internal static class MeshoptStream
{
    private static int BlockCount(int stride) => Math.Min(256, 8192 / stride & ~15);

    internal static void Attributes(ReadOnlySpan<byte> source, Span<byte> output, int stride)
    {
        int tail = Math.Max(32, stride);
        if (source.Length <= tail || source[0] != 0xa0) throw new InvalidDataException("Expected meshopt attribute stream v0.");
        var baseline = source[^stride..];
        var encoded = source[1..^tail];
        int step = BlockCount(stride);
        for (int start = 0; start < output.Length; start += step * stride)
        {
            int count = Math.Min(step, (output.Length - start) / stride);
            for (int lane = 0; lane < stride; lane++)
            {
                byte previous = start == 0 ? baseline[lane] : output[start + lane - stride];
                var modes = Take(ref encoded, (count + 63) / 64);
                for (int first = 0; first < count; first += 16)
                {
                    int mode = modes[first / 64] >> (first / 16 % 4 * 2) & 3;
                    // Repeated attribute lanes, especially zeroes in animation tracks, have no payload.
                    if (mode == 0)
                    {
                        for (int i = 0; i < Math.Min(16, count - first); i++)
                            output[start + (first + i) * stride + lane] = previous;
                        continue;
                    }
                    int bits = 1 << mode;
                    int mask = (1 << bits) - 1;
                    var fixedPart = Take(ref encoded, bits * 2);
                    for (int i = 0; i < 16; i++)
                    {
                        int bit = i * bits;
                        int z = (fixedPart[bit / 8] >> (8 - bits - (bit & 7))) & mask;
                        if (bits is 2 or 4 && z == mask) z = Take(ref encoded, 1)[0];
                        if (first + i >= count) continue;
                        previous = unchecked((byte)(previous + ((z >> 1) ^ -(z & 1))));
                        output[start + (first + i) * stride + lane] = previous;
                    }
                }
            }
        }
        if (!encoded.IsEmpty) throw new InvalidDataException("Extra meshopt attribute data.");
    }

    internal static void Sequence(ReadOnlySpan<byte> source, Span<byte> output, int stride)
    {
        if (source.Length < 5 || source[0] != 0xd1) throw new InvalidDataException("Expected meshopt index sequence v1.");
        var encoded = source[1..^4];
        Span<uint> history = stackalloc uint[2] { 0, 0 };
        for (int pos = 0; pos < output.Length; pos += stride)
        {
            uint value = 0;
            for (int shift = 0; ; shift += 7)
            {
                byte next = Take(ref encoded, 1)[0];
                if (shift == 28 && next > 15) throw new InvalidDataException("Oversized meshopt index.");
                value |= (uint)(next & 127) << shift;
                if (next < 128) break;
            }
            uint delta = (value >> 2) ^ unchecked(0u - ((value >> 1) & 1));
            int slot = (int)(value & 1);
            uint index = history[slot] = unchecked(history[slot] + delta);
            if (stride == 4) BinaryPrimitives.WriteUInt32LittleEndian(output[pos..], index);
            else if (index <= ushort.MaxValue) BinaryPrimitives.WriteUInt16LittleEndian(output[pos..], (ushort)index);
            else throw new InvalidDataException("Index overflows the mesh's 16-bit index buffer.");
        }
        if (!encoded.IsEmpty) throw new InvalidDataException("Extra meshopt index data.");
    }

    private static ReadOnlySpan<byte> Take(ref ReadOnlySpan<byte> source, int count)
    {
        if (source.Length < count) throw new InvalidDataException("Truncated meshopt stream.");
        var part = source[..count];
        source = source[count..];
        return part;
    }

    internal static void PackAttributes(ReadOnlySpan<byte> input, int stride, Stream output)
    {
        output.WriteByte(0xa0);
        Span<byte> codes = stackalloc byte[16];
        Span<byte> groups = stackalloc byte[256];
        Span<byte> modes = stackalloc byte[4];
        int step = BlockCount(stride);
        for (int start = 0; start < input.Length; start += step * stride)
        {
            int count = Math.Min(step, (input.Length - start) / stride);
            for (int lane = 0; lane < stride; lane++)
            {
                modes.Clear();
                int length = 0;
                int previous = input[Math.Max(0, start - stride) + lane];
                for (int first = 0; first < count; first += 16)
                {
                    codes.Clear();
                    int two = 4, four = 8;
                    for (int i = 0; i < Math.Min(16, count - first); i++)
                    {
                        int next = input[start + (first + i) * stride + lane];
                        int delta = unchecked((sbyte)(next - previous));
                        previous = next;
                        byte z = (byte)((delta << 1) ^ (delta >> 7));
                        codes[i] = z;
                        if (z >= 3) two++;
                        if (z >= 15) four++;
                    }
                    if (!codes.ContainsAnyExcept((byte)0)) continue;
                    int mode = Math.Min(two, four) >= 16 ? 3 : two <= four ? 1 : 2;
                    modes[first / 64] |= (byte)(mode << (first / 16 % 4 * 2));
                    if (mode == 3)
                    {
                        codes.CopyTo(groups[length..]);
                        length += 16;
                        continue;
                    }
                    int bits = 1 << mode;
                    int max = (1 << bits) - 1;
                    var packed = groups.Slice(length, bits * 2);
                    packed.Clear();
                    length += packed.Length;
                    for (int i = 0; i < 16; i++)
                    {
                        int bit = i * bits;
                        packed[bit / 8] |= (byte)(Math.Min(codes[i], max) << (8 - bits - (bit & 7)));
                        if (codes[i] >= max) groups[length++] = codes[i];
                    }
                }
                output.Write(modes[..((count + 63) / 64)]);
                output.Write(groups[..length]);
            }
        }
        if (stride < 32) output.Write(new byte[32 - stride]);
        output.Write(input[..stride]);
    }

    internal static void PackSequence(ReadOnlySpan<byte> input, int stride, Stream output)
    {
        output.WriteByte(0xd1);
        Span<uint> history = stackalloc uint[2] { 0, 0 };
        for (int pos = 0; pos < input.Length; pos += stride)
        {
            uint index = stride == 4 ? BinaryPrimitives.ReadUInt32LittleEndian(input[pos..]) : BinaryPrimitives.ReadUInt16LittleEndian(input[pos..]);
            static uint ZigZag(uint value) => (value << 1) ^ (uint)((int)value >> 31);
            uint a = ZigZag(index - history[0]), b = ZigZag(index - history[1]);
            int slot = b < a ? 1 : 0;
            history[slot] = index;
            uint code = Math.Min(a, b);
            if (code > int.MaxValue) throw new InvalidDataException("Meshopt index delta is out of range.");
            code = (code << 1) | (uint)slot;
            while (code >= 128)
            {
                output.WriteByte((byte)(code | 128));
                code >>= 7;
            }
            output.WriteByte((byte)code);
        }
        output.Write([0, 0, 0, 0]);
    }
}
