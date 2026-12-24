using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using Duxel.Core;
using Duxel.Game;
using Duxel.Game.Content;

internal static partial class Program
{
    private static void FilmPixelTests()
    {
        var random = new Random(31);
        // A whole row takes several pixels at a time. Columns of one pixel are painted one by one.
        const int width = 61, height = 24;
        var (rows, columns) = (new UiOffscreenSurface(width, height), new UiOffscreenSurface(width, height));
        var (a, b) = (new FilmCanvas(rows), new FilmCanvas(columns));
        int different = 0;
        for (int round = 0; round < 300; round++)
        {
            foreach (ref var pixel in rows.Colors)
                pixel = new((uint)random.NextInt64(1L << 32) | (random.Next(40) == 0 ? 0 : 0xff000000));
            rows.Colors.CopyTo(columns.Colors);
            var color = new UiColor((uint)random.NextInt64(1L << 32));
            float left = 0, top = 0, right = width, bottom = height;
            if (round % 2 == 0) new FilmShade(new(width, height, 30, 1), color, [new(0, 1), new(1, 1)]).Draw(rows);
            else
            {
                left = random.NextSingle() * 9;
                right = width - random.NextSingle() * 9;
                top = random.NextSingle() * 3;
                bottom = height - random.NextSingle() * 3;
                a.Fill([new(left, top), new(right, top), new(right, bottom), new(left, bottom)], color);
            }
            for (int x = (int)left; x < right; x++)
            {
                float from = Math.Max(left, x), to = Math.Min(right, x + 1);
                b.Fill([new(from, top), new(to, top), new(to, bottom), new(from, bottom)], color);
            }
            if (!rows.Colors.SequenceEqual(columns.Colors)) different++;
        }
        Check(different == 0, "Rows of one color match the same pixels painted one by one");
        PlatePixelTests(random);
    }

    private static void PlatePixelTests(Random random)
    {
        var root = Directory.CreateTempSubdirectory("duxel-plates-");
        try
        {
            var background = new UiColor(33, 44, 55);
            int different = 0, plates = 0;
            // 0 is gray, 2 RGB and 6 RGBA. Gray files and a transparent color need the general decoder.
            foreach (var (type, width, height, hole) in Enumerable.Range(1, 21).SelectMany(w => new[] { (2, w, 9, false), (6, w, 7, false) })
                .Concat([(2, 331, 260, false), (6, 270, 301, false), (0, 37, 12, false), (2, 25, 14, true)]))
            {
                int channels = type switch { 0 => 1, 2 => 3, _ => 4 };
                var samples = new byte[width * height * channels];
                for (int i = 0; i < samples.Length; i++)
                    samples[i] = (byte)(random.Next(3) == 0 ? random.Next(256) : i < channels ? 90 : samples[i - channels] + random.Next(-3, 4));
                if (hole) samples.AsSpan(0, 3).CopyTo(samples.AsSpan(60));
                var expected = new byte[width * height * 4];
                for (int i = 0; i < width * height; i++)
                {
                    var source = samples.AsSpan(i * channels, channels);
                    int alpha = hole && source.SequenceEqual(samples.AsSpan(0, 3)) ? 0 : channels == 4 ? source[3] : 255;
                    for (int k = 0; k < 3; k++)
                        expected[i * 4 + k] = (byte)((source[channels == 1 ? 0 : k] * alpha + (byte)(background.Rgba >> 8 * k) * (255 - alpha) + 127) / 255);
                    expected[i * 4 + 3] = 255;
                }
                if (Bake(Png(type, width, height, samples, hole ? samples[..3] : null, random), width, height).RgbaSha256 !=
                    Convert.ToHexString(SHA256.HashData(expected))) different++;
            }
            Check(plates == 46 && different == 0, "Plates of every filter, width and pixel format keep their pixels");
            var whole = Png(2, 20, 20, new byte[1200], null, random);
            int packed = whole.AsSpan().LastIndexOf("IDAT"u8);
            Throws<InvalidOperationException>(() => Bake([.. whole[..(packed - 4)], .. whole[^12..]], 20, 20), "Report a plate with missing data");
            Says<InvalidDataException>("000001.png", () => Bake(whole[..5], 20, 20), "Name the file that ends too early");

            FilmPlateFrame Bake(byte[] png, int width, int height)
            {
                string folder = root.CreateSubdirectory($"plate{plates++}").FullName;
                File.WriteAllBytes(Path.Join(folder, "000001.png"), png);
                var descriptor = FilmPlate.Describe(folder, new(width, height, 30, 1));
                Directory.Move(folder, Path.Join(root.FullName, FilmPlate.Key(descriptor)));
                return FilmPlate.Probe(root.FullName, descriptor, 0, 1, background).Single();
            }
        }
        finally { root.Delete(true); }
    }

    /// <summary>Pack a picture with a random filter per line and its data in three chunks.</summary>
    private static byte[] Png(int type, int width, int height, byte[] samples, byte[]? transparent, Random random)
    {
        int channels = samples.Length / (width * height), line = width * channels;
        using var packed = new MemoryStream();
        using (var stream = new ZLibStream(packed, CompressionLevel.Fastest, true))
            for (int y = 0; y < height; y++)
            {
                int filter = random.Next(5);
                stream.WriteByte((byte)filter);
                for (int i = 0; i < line; i++)
                {
                    int at = y * line + i;
                    int left = i < channels ? 0 : samples[at - channels], above = y == 0 ? 0 : samples[at - line];
                    int corner = i < channels || y == 0 ? 0 : samples[at - line - channels];
                    int guess = filter switch
                    {
                        1 => left,
                        2 => above,
                        3 => (left + above) / 2,
                        4 => new[] { left, above, corner }.MinBy(value => Math.Abs(left + above - corner - value)),
                        _ => 0
                    };
                    stream.WriteByte((byte)(samples[at] - guess));
                }
            }
        using var file = new MemoryStream();
        file.Write([137, 80, 78, 71, 13, 10, 26, 10]);
        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = 8;
        header[9] = (byte)type;
        Chunk("IHDR"u8, header);
        if (transparent != null) Chunk("tRNS"u8, [.. transparent.SelectMany(value => new byte[] { 0, value })]);
        var data = packed.ToArray();
        int third = data.Length / 3;
        Chunk("IDAT"u8, data[..third]);
        Chunk("IDAT"u8, data[third..(2 * third)]);
        Chunk("IDAT"u8, data[(2 * third)..]);
        Chunk("IEND"u8, []);
        return file.ToArray();

        void Chunk(ReadOnlySpan<byte> kind, ReadOnlySpan<byte> content)
        {
            Span<byte> number = stackalloc byte[4];
            BinaryPrimitives.WriteInt32BigEndian(number, content.Length);
            file.Write(number);
            file.Write(kind);
            file.Write(content);
            // No reader here looks at the checksum.
            file.Write(number);
        }
    }
}
