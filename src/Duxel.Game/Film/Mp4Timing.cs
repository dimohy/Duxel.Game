using static System.Buffers.Binary.BinaryPrimitives;

namespace Duxel.Game;

/// <summary>Media Foundation writes complete AAC packets even when the picture ends inside one.
/// Limit presentation with an ISO BMFF edit on our staging file. Never modify the source or encoded samples.</summary>
internal static class Mp4Timing
{
    private readonly record struct Box(int Offset, int Size)
    {
        internal int Body => Offset + 8;
        internal int End => Offset + Size;
    }

    // Only the trailing movie header emitted by the Windows file sink is materialized. mdat may exceed 4 GiB.
    private static byte[] ReadMovie(FileStream stream)
    {
        Span<byte> header = stackalloc byte[8];
        for (long start = 0; start <= stream.Length - 8;)
        {
            stream.Position = start;
            stream.ReadExactly(header);
            long size = ReadUInt32BigEndian(header);
            if (header[4..].SequenceEqual("moov"u8))
            {
                if (size < 8 || size > Array.MaxLength || start != stream.Length - size)
                    throw new InvalidDataException("Expected a trailing Media Foundation movie header.");
                byte[] movie = new byte[size];
                header.CopyTo(movie);
                stream.ReadExactly(movie.AsSpan(8));
                return movie;
            }
            if (size == 1)
            {
                stream.ReadExactly(header);
                size = ReadInt64BigEndian(header);
            }
            if (size < 8 || size > stream.Length - start) break;
            start += size;
        }
        throw new InvalidDataException("Media Foundation did not finalize a movie header.");
    }

    private static Box Find(byte[] data, Box parent, ReadOnlySpan<byte> type, int skip = 0, bool optional = false)
    {
        for (int at = parent.Body; at <= parent.End - 8;)
        {
            int size = ReadInt32BigEndian(data.AsSpan(at));
            if (size < 8 || size > parent.End - at) throw new InvalidDataException("Invalid movie box size.");
            if (data.AsSpan(at + 4, 4).SequenceEqual(type) && skip-- == 0) return new(at, size);
            at += size;
        }
        if (optional) return default;
        throw new InvalidDataException($"Missing movie box {System.Text.Encoding.ASCII.GetString(type)}.");
    }

    private static int ScaleOffset(byte[] data, Box box) => box.Body + (data[box.Body] switch
    {
        0 => 12, 1 => 20, _ => throw new InvalidDataException("Unsupported MP4 time field.")
    });

    private static long Duration(byte[] data, Box box, int offset) => data[box.Body] == 0
        ? ReadUInt32BigEndian(data.AsSpan(offset)) : ReadInt64BigEndian(data.AsSpan(offset));

    private static void SetDuration(byte[] data, Box box, int offset, long value)
    {
        if (data[box.Body] == 0) WriteUInt32BigEndian(data.AsSpan(offset), checked((uint)value));
        else WriteInt64BigEndian(data.AsSpan(offset), value);
    }

    internal static void CheckAndTrim(string path, FilmFormat format, int frames, bool audio)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var bytes = ReadMovie(stream);
        var moov = new Box(0, bytes.Length);
        var movie = Find(bytes, moov, "mvhd"u8);
        int scalePosition = ScaleOffset(bytes, movie);
        uint scale = ReadUInt32BigEndian(bytes.AsSpan(scalePosition));
        long duration = ((long)frames * scale + format.FrameRate / 2) / format.FrameRate;
        Box sound = default;
        bool verifiedVideo = false, padded = false;
        for (int index = 0; index < (audio ? 2 : 1); ++index)
        {
            var track = Find(bytes, moov, "trak"u8, index);
            var media = Find(bytes, track, "mdia"u8);
            var handler = Find(bytes, media, "hdlr"u8);
            var kind = bytes.AsSpan(handler.Body + 8, 4);
            var header = Find(bytes, media, "mdhd"u8);
            int position = ScaleOffset(bytes, header);
            var rate = ReadUInt32BigEndian(bytes.AsSpan(position));
            long length = Duration(bytes, header, position + 4);
            if (kind.SequenceEqual("vide"u8))
            {
                var table = Find(bytes, Find(bytes, media, "minf"u8), "stbl"u8);
                var sizes = Find(bytes, table, "stsz"u8);
                if (ReadUInt32BigEndian(bytes.AsSpan(sizes.Body + 8)) != frames ||
                    Math.Abs(length - (double)frames * rate / format.FrameRate) > 1)
                    throw new InvalidDataException("The encoded video does not match the frame count or duration.");
                verifiedVideo = true;
            }
            else if (kind.SequenceEqual("soun"u8))
            {
                if (rate != FilmFormat.SampleRate || length < format.AudioAt(frames) - 1 ||
                    length > format.AudioAt(frames) + 1024)
                    throw new InvalidDataException("The encoded audio is not aligned with the video.");
                sound = track;
                padded = length * scale > duration * rate;
            }
            var tkhd = Find(bytes, track, "tkhd"u8);
            SetDuration(bytes, tkhd, ScaleOffset(bytes, tkhd) + 8, duration);
        }
        if (!verifiedVideo || (audio && sound.Size == 0)) throw new InvalidDataException("A required MP4 stream is missing.");
        SetDuration(bytes, movie, scalePosition + 4, duration);

        long start = stream.Length - bytes.Length;
        stream.Position = start;
        if (!padded)
        {
            stream.Write(bytes);
            return;
        }

        if (Find(bytes, sound, "edts"u8, optional: true).Size != 0)
            throw new InvalidDataException("Unexpected pre-existing edit in a new movie.");
        int cut = Find(bytes, sound, "tkhd"u8).End;
        // A single 1x edit from media time zero to the exact movie duration. Version 1 has 64-bit times.
        Span<byte> edit = stackalloc byte[44];
        edit.Clear();
        WriteInt32BigEndian(edit, edit.Length);
        "edts"u8.CopyTo(edit[4..]);
        WriteInt32BigEndian(edit[8..], edit.Length - 8);
        "elst"u8.CopyTo(edit[12..]);
        edit[16] = 1;
        WriteInt32BigEndian(edit[20..], 1);
        WriteInt64BigEndian(edit[24..], duration);
        WriteInt16BigEndian(edit[40..], 1);
        WriteInt32BigEndian(bytes, checked(moov.Size + edit.Length));
        WriteInt32BigEndian(bytes.AsSpan(sound.Offset), checked(sound.Size + edit.Length));
        stream.Write(bytes.AsSpan(0, cut));
        stream.Write(edit);
        stream.Write(bytes.AsSpan(cut));
    }
}
