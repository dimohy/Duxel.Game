using System.Runtime.InteropServices;
using Duxel.Core;
using Duxel.Game;

internal static partial class Program
{
    private static UiOffscreenSurface NoisySurface(int width, int height, int seed)
    {
        var surface = new UiOffscreenSurface(width, height);
        var random = new Random(seed);
        random.NextBytes(surface.RgbaPixels);
        // Flat areas and hard edges reach the branches that random pixels almost never do.
        for (int y = 0; y < height / 2; y++) surface.Colors.Slice(y * width, width / 3).Fill(new(250, 251, 247, 90));
        for (int i = 0; i < surface.Depth.Length; i++) surface.Depth[i] = random.NextSingle();
        return surface;
    }

    private static void FilmFinishTests()
    {
        void Compare(int width, int height, UiSurfacePass pass, UiSurfacePass reference, string name)
        {
            var first = NoisySurface(width, height, 7);
            var second = NoisySurface(width, height, 41);
            var actual = new UiOffscreenSurface(width, height);
            var expected = new UiOffscreenSurface(width, height);
            foreach (var (seconds, mix) in new[] { (0d, 0f), (1.37, .31f), (7.9, .5f), (3.1, .78f), (2, 1f) })
            {
                actual.Composite(first, second, seconds, mix, pass);
                expected.Composite(first, second, seconds, mix, reference);
                if (!actual.RgbaPixels.SequenceEqual(expected.RgbaPixels) ||
                    !MemoryMarshal.AsBytes(actual.Depth).SequenceEqual(MemoryMarshal.AsBytes(expected.Depth)))
                    throw new InvalidOperationException($"{name} changed at {width}x{height}, {seconds} s, mix {mix}.");
            }
        }

        foreach (var (width, height) in new[] { (97, 61), (300, 420), (1, 5) })
        {
            Compare(width, height, new FilmWatercolor().Finish, new WatercolorReference().Finish, "Watercolor");
            Compare(width, height, new FilmWatercolor(2, 2, 1.4f).Finish, new WatercolorReference(2, 2, 1.4f).Finish, "Wet watercolor");
        }
        Check(true, "Watercolor finish matches the reference pixels and depths bit for bit");
    }
}
