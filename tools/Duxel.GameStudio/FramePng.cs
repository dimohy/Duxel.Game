using System.Buffers.Binary;
using System.IO.Compression;
using System.IO.Hashing;
using Duxel.Core;

internal static class FramePng
{
    internal static void Save(string path, UiImageData frame)
    {
        if (frame.Width < 1 || frame.Height < 1 || frame.RgbaPixels.Length != checked(frame.Width * frame.Height * 4))
            throw new InvalidDataException("Invalid screenshot size.");
        using var target = File.Open(path, FileMode.CreateNew, FileAccess.Write);
        target.Write([137, 80, 78, 71, 13, 10, 26, 10]);
        Span<byte> header = stackalloc byte[13];
        header.Clear();
        BinaryPrimitives.WriteInt32BigEndian(header, frame.Width);
        BinaryPrimitives.WriteInt32BigEndian(header[4..], frame.Height);
        header[8] = 8;
        header[9] = 6;
        WriteChunk(target, "IHDR"u8, header);
        using var data = new MemoryStream();
        using (var stream = new ZLibStream(data, CompressionLevel.Fastest, leaveOpen: true))
        {
            int stride = checked(frame.Width * 4);
            for (int y = 0; y < frame.Height; y++)
            {
                stream.WriteByte(0);
                stream.Write(frame.RgbaPixels.AsSpan(y * stride, stride));
            }
        }
        WriteChunk(target, "IDAT"u8, data.GetBuffer().AsSpan(0, checked((int)data.Length)));
        WriteChunk(target, "IEND"u8, []);
    }

    private static void WriteChunk(Stream stream, ReadOnlySpan<byte> name, ReadOnlySpan<byte> contents)
    {
        Span<byte> value = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(value, contents.Length);
        stream.Write(value);
        stream.Write(name);
        stream.Write(contents);
        var crc = new Crc32();
        crc.Append(name);
        crc.Append(contents);
        BinaryPrimitives.WriteUInt32BigEndian(value, crc.GetCurrentHashAsUInt32());
        stream.Write(value);
    }
}
