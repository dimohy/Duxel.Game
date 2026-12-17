using System.Buffers.Binary;

namespace Duxel.Game;

/// <summary>
/// Bounded single-stream Ogg Opus for game music. Export with 20 ms packets,
/// zero header gain, mono or stereo, and no packet split across page boundaries.
/// Container checks run before either the desktop or browser decoder sees untrusted data.
/// </summary>
public sealed class OpusTrack
{
    public const int Rate = 48000, PacketFrames = 960, MaxBytes = 4_000_000, MaxSeconds = 240;
    public const string Asset = "Assets/music.json";
    public int Channels { get; private init; }
    public int PreSkip { get; private init; }
    public int Frames { get; private init; }
    public double Duration => Frames / (double)Rate;
    public IReadOnlyList<ReadOnlyMemory<byte>> Packets { get; private init; } = [];
    private OpusTrack() { }

    private static readonly uint[] Table = BuildTable();
    private static uint[] BuildTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < table.Length; ++i)
        {
            uint crc = i << 24;
            for (int n = 0; n < 8; ++n)
                crc = (crc << 1) ^ ((crc & 0x80000000) != 0 ? 0x04c11db7u : 0);
            table[i] = crc;
        }
        return table;
    }

    private static uint Checksum(ReadOnlySpan<byte> page)
    {
        uint crc = 0;
        for (int i = 0; i < page.Length; ++i)
            crc = (crc << 8) ^ Table[(crc >> 24) ^ (i is >= 22 and < 26 ? 0u : page[i])];
        return crc;
    }

    /// <summary>Packet slices borrow the supplied memory. Do not mutate it while decoding.</summary>
    public static OpusTrack Read(ReadOnlyMemory<byte> source)
    {
        static void Require(bool valid)
        {
            if (!valid) throw new InvalidDataException("Expected a complete mono or stereo Ogg Opus track with 20 ms packets.");
        }

        Require(source.Length is > 0 and <= MaxBytes);
        var packets = new List<ReadOnlyMemory<byte>>();
        int pageNumber = 0, channels = 0, preSkip = 0;
        uint serial = 0;
        long end = 0;
        bool last = false;
        while (!source.IsEmpty)
        {
            var data = source.Span;
            Require(!last && data.Length >= 28 && data.StartsWith("OggS"u8) && data[4] == 0);
            if (pageNumber == 0) serial = BinaryPrimitives.ReadUInt32LittleEndian(data[14..]);
            Require(BinaryPrimitives.ReadUInt32LittleEndian(data[14..]) == serial &&
                BinaryPrimitives.ReadUInt32LittleEndian(data[18..]) == pageNumber);
            last = data[5] == 4;
            Require(pageNumber == 0 ? data[5] == 2 : data[5] == 0 || last && pageNumber > 1);
            end = BinaryPrimitives.ReadInt64LittleEndian(data[6..]);
            int segments = data[26], cursor = 27 + segments, size = 0;
            Require(segments > 0 && data.Length >= cursor && data[cursor - 1] != 255);
            for (int n = 0; n < segments; ++n)
            {
                int lace = data[27 + n];
                size += lace;
                if (lace == 255) continue;
                Require(size > 0 && cursor + size <= data.Length);
                var packet = source.Slice(cursor, size);
                var bytes = packet.Span;
                if (pageNumber == 0)
                {
                    Require(n == segments - 1 && size == 19 && bytes.StartsWith("OpusHead"u8) &&
                        bytes[8] == 1 && bytes[9] is 1 or 2 && bytes[16] == 0 && bytes[17] == 0 && bytes[18] == 0);
                    channels = bytes[9];
                    preSkip = BinaryPrimitives.ReadUInt16LittleEndian(bytes[10..]);
                }
                else if (pageNumber == 1)
                {
                    Require(n == segments - 1 && size is >= 16 and <= 8192 && bytes.StartsWith("OpusTags"u8));
                }
                else
                {
                    int toc = bytes[0], config = toc >> 3;
                    bool twenty = config < 12 ? config % 4 == 1 : config < 16 ? config % 2 == 1 : config % 4 == 3;
                    Require((toc & 3) == 0 && twenty && size <= 1276 &&
                        packets.Count < (MaxSeconds * Rate + ushort.MaxValue) / PacketFrames + 1);
                    packets.Add(packet);
                }
                cursor += size;
                size = 0;
            }
            int frames = packets.Count * PacketFrames;
            Require(last ? end > frames - PacketFrames && end <= frames : end == frames);
            Require(Checksum(data[..cursor]) == BinaryPrimitives.ReadUInt32LittleEndian(data[22..]));
            source = source[cursor..];
            ++pageNumber;
        }
        Require(last && end > preSkip && end - preSkip <= Rate * MaxSeconds);
        return new() { Channels = channels, PreSkip = preSkip, Frames = (int)end - preSkip, Packets = packets.AsReadOnly() };
    }
}
