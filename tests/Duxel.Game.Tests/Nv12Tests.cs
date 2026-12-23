using System.Reflection;
using Duxel.Game;

internal static partial class Program
{
    private delegate void Nv12Convert(ReadOnlySpan<byte> rgba, Span<byte> nv12, int width, int height);

    private static void Nv12Tests()
    {
        var convert = typeof(Film).Assembly.GetType("Duxel.Game.Nv12", true)!
            .GetMethod("Convert", BindingFlags.Static | BindingFlags.NonPublic)!.CreateDelegate<Nv12Convert>();
        var random = new Random(23);

        void Compare(byte[] rgba, int width, int height)
        {
            // Guard bytes catch a vector store past the end of the last row.
            var actual = new byte[width * height * 3 / 2 + 32];
            actual.AsSpan().Fill(0xa5);
            var expected = actual.ToArray();
            convert(rgba, actual.AsSpan(0, actual.Length - 32), width, height);
            Nv12Reference(rgba, expected, width, height);
            if (!actual.AsSpan().SequenceEqual(expected))
                throw new InvalidOperationException($"NV12 bytes changed at {width}x{height}.");
        }

        foreach (int width in new[] { 2, 4, 14, 16, 18, 30, 32, 34, 46, 62, 64, 130, 640 })
        foreach (int height in new[] { 2, 4, 10 })
        {
            var pixels = new byte[width * height * 4];
            random.NextBytes(pixels);
            Compare(pixels, width, height);
            for (int i = 0; i < pixels.Length; i++) pixels[i] = random.Next(2) == 0 ? (byte)0 : (byte)255;
            Compare(pixels, width, height);
        }
        // Every luma rounding boundary, and each primary extreme, in flat 2x2 groups.
        var ramp = new byte[256 * 64 * 4];
        for (int channel = 0; channel < 8; channel++)
        {
            for (int i = 0; i < 256 * 64; i++)
                for (int c = 0; c < 4; c++)
                    ramp[i * 4 + c] = c == 3 ? (byte)(i * 7) : (channel & (1 << c)) != 0 ? (byte)i : (byte)(i / 256 * 4);
            Compare(ramp, 256, 64);
        }
        Check(true, "NV12 vector and scalar paths produce the reference bytes");
    }

    private static void Nv12Reference(ReadOnlySpan<byte> rgba, Span<byte> nv12, int width, int height)
    {
        int uv = width * height;
        for (int y = 0; y < height; y += 2)
        for (int x = 0; x < width; x += 2)
        {
            int r = 0, g = 0, b = 0;
            for (int row = 0; row < 2; ++row)
            {
                int top = (y + row) * width + x;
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
            nv12[uv++] = (byte)(128 + ((-6596 * r - 22189 * g + 28785 * b + 131072) >> 18));
            nv12[uv++] = (byte)(128 + ((28785 * r - 26145 * g - 2640 * b + 131072) >> 18));
        }
    }
}
