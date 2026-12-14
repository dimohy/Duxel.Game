using Duxel.Core;
using Duxel.Game;
using static System.Math;

namespace Duxel.GameStudio.Projects;

/// <summary>Build the original Tidekeep landscape once when Studio creates a project.
/// The editable world is saved as Assets/World.dxv. No level generator is needed in the player.</summary>
internal static class Island
{
    private const byte Grass = 1, Chalk = 2, Coral = 3, Wood = 4, Pine = 5, Teal = 6, Honey = 7,
        Sand = 8, Slate = 9, Leaf = 10, Meadow = 11, Rock = 12, Moss = 13, Bark = 14, Light = 15,
        Shadow = 16, Aqua = 17, Foam = 18, Poppy = 19, Reed = 20, Canvas = 21, Azure = 22;

    private static UiColor C(int value) => new((byte)(value >> 16), (byte)(value >> 8), (byte)value);
    private static VoxelMaterial M(int value) => new(C(value));

    public static byte[] Create()
    {
        var map = new VoxelWorld([
            new(C(0x94cc4e), C(0x769646), C(0x7c593a)), M(0xfff1ce), M(0xe34535), M(0xc78146), M(0x147159),
            M(0x148c99), M(0xffb535), M(0xf9d28b), M(0x253859), M(0x2baa65),
            new(C(0xb2d954), C(0x7b9b3e), C(0x885338)), M(0x8c8583), M(0x668636), M(0x743f31),
            M(0xffe586), M(0x545375), M(0x38d3d0), M(0xbefff2), M(0xfe7250), M(0xe89e48), M(0xfffcf0), M(0x3285bc)
        ]);
        var rng = new Random(1701);
        void Box(int x, int y, int z, int w, int h, int d, byte id)
        {
            for (int k = z; k < z + d; k++)
                for (int j = y; j < y + h; j++)
                    for (int i = x; i < x + w; i++) map[i, j, k] = id;
        }

        int Height(int x, int z)
        {
            double r = Sqrt(x * x / 580d + z * z / 350d) + .04 * Sin(.7 * x) + .05 * Cos(.63 * z - .2 * x);
            if (r > 1.09) return -1;
            if (r > .95) return 0;
            int ground = r > .81 ? 2 : r > .66 ? 4 : 5;
            if (x < -2 && z < 5 && r < .84) ground = 7;
            if (x is >= 3 and <= 15 && z is >= -8 and <= 3) ground = 5;
            if (x is >= -2 and <= 2 && z >= 7) ground = Max(0, 5 - (z - 8) / 2);
            return ground;
        }

        for (int z = -23; z <= 23; z++)
            for (int x = -28; x <= 28; x++)
            {
                int top = Height(x, z);
                if (top < 0)
                {
                    if (x * x / 800d + z * z / 530d < 1 + rng.NextDouble() * .18)
                        map[x, -1, z] = rng.Next(34) == 0 ? Foam : Aqua;
                    continue;
                }
                for (int y = -1; y < top; y++)
                    map[x, y, z] = rng.Next(10) switch { 0 => Shadow, 1 => Sand, 2 => Moss, _ => Rock };
                bool path = Abs(x) <= 1 && z >= 2 || Abs(z - 3) <= 1 && x is > -9 and < 9;
                map[x, top, z] = top == 0 || path ? (rng.Next(6) == 0 ? Reed : Sand) :
                    rng.Next(5) == 0 ? Meadow : Grass;
            }

        void Fir(int x, int z, int h)
        {
            int y = Height(x, z) + 1;
            Box(x, y, z, 1, h, 1, Bark);
            for (int i = 0; i < h - 1; i++)
            {
                int radius = i == 0 ? 0 : Min(3, (i + 1) / 2);
                if (i % 3 == 1 && i > 2) radius--;
                for (int u = -radius; u <= radius; u++)
                    for (int v = -radius; v <= radius; v++)
                        if (Abs(u) + Abs(v) <= radius + 1)
                            map[x + u, y + h - i, z + v] = i % 3 == 2 || u + v < -2 ? Pine : Leaf;
            }
        }
        foreach (var (x, z, h) in new[] { (-16, -5, 9), (-17, 1, 7), (-14, 5, 6), (-4, -11, 7),
                     (1, -10, 11), (5, -12, 8), (15, -7, 9), (19, -3, 7), (17, 3, 6), (-9, 10, 6), (11, 10, 5) })
            Fir(x, z, h);

        // Chalk and vermilion beacon on the high west terrace.
        const int tx = -8, tz = -3;
        void Disc(int y, double radius, byte id)
        {
            for (int x = -5; x <= 5; x++)
                for (int z = -5; z <= 5; z++)
                    if (x * x + z * z <= radius * radius) map[tx + x, y, tz + z] = id;
        }
        Disc(8, 4.3, Slate);
        for (int y = 9; y <= 23; y++)
            Disc(y, y <= 12 ? 3.65 : y < 18 ? 3.2 : 2.85, y is >= 12 and <= 14 or >= 19 and <= 21 ? Coral : Chalk);
        Box(tx, 9, tz + 3, 1, 3, 1, Bark);
        Box(tx + 3, 15, tz, 1, 2, 1, Slate);
        Box(tx, 18, tz + 2, 1, 1, 1, Slate);
        Disc(23, 3.3, Bark);
        Disc(24, 4.15, Slate);
        Disc(25, 2.75, Coral);
        for (int i = 26; i <= 28; i++) Disc(i, 2.25, i == 27 ? Light : Honey);
        foreach (int side in new[] { -1, 1 })
        {
            Box(tx + side * 2, 26, tz, 1, 3, 1, Slate);
            Box(tx, 26, tz + side * 2, 1, 3, 1, Slate);
        }
        Disc(29, 3.25, Coral);
        Disc(30, 2.5, Coral);
        Disc(31, 1.5, Poppy);
        Box(tx, 32, tz, 1, 4, 1, Slate);
        Box(tx + 1, 34, tz, 3, 2, 1, Honey);

        // Boat shed, roof ridge and chimney.
        Box(4, 6, -6, 10, 5, 7, Chalk);
        for (int i = 0; i < 6; i++)
        {
            Box(4 + i, 11 + i, -6, 10 - i * 2, 1, 7, i % 2 == 0 ? Wood : Honey);
            Box(3 + i, 11 + i, -7, 1, 1, 9, i == 5 ? Slate : Teal);
            Box(14 - i, 11 + i, -7, 1, 1, 9, i == 5 ? Slate : Teal);
        }
        Box(8, 6, 0, 2, 4, 1, Bark);
        Box(5, 8, 0, 2, 2, 1, Light);
        Box(11, 8, 0, 2, 2, 1, Light);
        Box(13, 8, -5, 1, 2, 3, Teal);
        Box(6, 13, -5, 1, 4, 2, Coral);
        Box(8, 12, 0, 2, 2, 1, Slate);
        for (int x = 4; x <= 13; x += 3) Box(x, 6, 1, 1, 5, 1, Wood);
        Box(3, 10, 1, 12, 1, 2, Teal);
        for (int z = 0; z <= 8; z += 2) Box(-13, Height(-13, z) + 1, z, 1, 2, 1, Wood);

        for (int n = 0; n < 88; n++)
        {
            int x = rng.Next(-17, 17), z = rng.Next(-8, 14), y = Height(x, z);
            if (map[x, y, z] is Grass or Meadow && map[x, y + 1, z] == 0)
                map[x, y + 1, z] = rng.Next(4) switch { 0 => Honey, 1 => Poppy, 2 => Moss, _ => Leaf };
        }

        // Jetty and a little sailboat.
        for (int z = 17; z <= 25; z++) Box(-2, 1, z, 5, 1, 1, z % 3 == 0 ? Reed : Wood);
        for (int z = 18; z <= 25; z += 3)
            foreach (int x in new[] { -3, 3 }) Box(x, 0, z, 1, 3, 1, Bark);
        Box(24, 0, 11, 9, 1, 3, Bark);
        Box(23, 1, 11, 11, 1, 3, Chalk);
        Box(24, 2, 11, 9, 1, 3, Azure);
        Box(28, 2, 12, 1, 10, 1, Bark);
        for (int y = 3; y <= 10; y++)
        {
            int w = (12 - y) / 2;
            Box(28 - w, y, 12, w, 1, 1, y is 4 or 5 ? Coral : Canvas);
            Box(29, y, 12, Max(1, w - 1), 1, 1, y < 6 ? Honey : Chalk);
        }
        Box(29, 11, 12, 2, 1, 1, Coral);

        using var stream = new MemoryStream();
        map.Save(stream);
        return stream.ToArray();
    }
}
