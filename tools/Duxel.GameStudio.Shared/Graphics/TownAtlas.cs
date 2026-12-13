using System.Numerics;
using Duxel.Core;
using Duxel.Game;

namespace Duxel.GameStudio;

/// <summary>Hand-drawn isometric sprites on a single texture. Positions are relative to the center of each lot.</summary>
internal sealed partial class TownAtlas
{
    private const int W = 72, H = 120, C = 8, R = 6, GroundY = 98;
    private readonly byte[] _pixels = new byte[W * C * H * R * 4];
    private readonly SpriteRegion _sheet;
    private int _frame;
    private const int Lawn = 0, Sand = 4, Water = 5, Pine = 9, Grove = 10, Home = 11, Shop = 12,
        Park = 13, Tower = 14, Solar = 15, Plaza = 16, Plain = 17, Select = 18, Offline = 19,
        Roof = 20, Taxi = 21, Ferry = 22, Road = 24;
    private const int Shade = 0x344858, Ivory = 0xfff0c1, Bark = 0x754747, Leaf = 0x33774e;
    private SpriteRegion Frame(int index) => _sheet.Cell(C, R, index);

    public TownAtlas(TextureStore store)
    {
        ReadOnlySpan<int> grass = [0x83c875, 0x95d27d, 0x89cd72, 0x90ce74];
        for (int i = 0; i < 4; i++)
        {
            _frame = Lawn + i;
            Diamond(0, 0, 34, grass[i]);
            for (int j = 0; j < 9; j++)
                Box((j * 27 + i * 3) % 30 - 15, (j * 7 + i) % 14 - 7, 3, 1, j % 3 == 0 ? 0xb6df7f : 0x73b96a);
            _frame = Water + i;
            Diamond(0, 0, 34, i % 2 == 1 ? 0x3897bc : 0x3a9ebf);
            Box(-14 + i * 4, 1, 9, 1, 0x86d8da);
            Box(-3 + i * 4, -4, 5, 1, 0x68c2d5);
            Box(4 - i, 7, 5, 1, 0x2586ae);
        }
        _frame = Sand;
        Diamond(0, 0, 34, 0xedcd90);
        Box(-8, 3, 4, 2, 0xcaab77); Box(1, -3, 6, 2, Ivory);
        _frame = Pine;
        Conifer(9, -4, 1); Conifer(-8, 4, 2);
        _frame = Grove;
        Oak(-8, -4); Oak(12, 2);
        _frame = Home; Cottage(false);
        _frame = Roof; Cottage(true);
        _frame = Shop; Storefront();
        _frame = Park;
        Diamond(0, 0, 28, 0x65ac62);
        Oak(14, -3); Oak(-14, -1);
        Block(0, 5, 13, 4, 0xffebbc, 0xb2ac97, Ivory);
        Diamond(0, 1, 10, 0x46a6c0); Box(-1, -7, 3, 9, 0x9af3f2);
        Oval(0, -8, 3, 2, 0xd1faf7);
        _frame = Tower; Apartments();
        _frame = Solar; SolarField();
        _frame = Plaza; TownHall();
        _frame = Plain; Diamond(0, 0, 32, 0xd0bc97); Diamond(0, -1, 28, 0xebdbb4);
        _frame = Select;
        Diamond(0, 0, 32, 0xfff1a2);
        Diamond(0, 0, 27, 0xffeaa3, 100);
        _frame = Offline;
        Oval(0, 0, 6, 6, 0xd9544e);
        Box(-1, -4, 2, 5, 0xffffff); Box(-1, 2, 2, 2, 0xffffff);
        _frame = Taxi;
        Block(0, 0, 6, 3, 0xcf5a32, 0xb74931, 0xffad32); Box(-2, -7, 5, 4, 0xffe173);
        _frame = Ferry;
        Oval(0, 0, 10, 4, 0x116b8f);
        Oval(0, -2, 12, 4, Ivory); Box(-1, -19, 2, 16, Shade);
        for (int k = 0; k < 13; k++) Box(1, -18 + k, 2 + k / 2, 1, 0xff805e);
        for (int mask = 0; mask < 16; mask++) { _frame = Road + mask; Street(mask); }
        _sheet = new(store.Add("Studio.Town", new(W * C, H * R, _pixels)).TextureId);
    }

    private void Pixel(int x, int y, int rgb, byte alpha = 255)
    {
        x += W / 2;
        y += GroundY;
        if ((uint)x >= W || (uint)y >= H) return;
        int i = ((_frame / C * H + y) * W * C + _frame % C * W + x) * 4;
        _pixels[i] = (byte)(rgb >> 16);
        _pixels[i + 1] = (byte)(rgb >> 8);
        _pixels[i + 2] = (byte)rgb;
        _pixels[i + 3] = alpha;
    }

    private void Box(int x, int y, int w, int h, int color)
    {
        for (int j = y; j < y + h; j++)
        for (int i = x; i < x + w; i++) Pixel(i, j, color);
    }

    private void Oval(int x, int y, int w, int h, int color, byte alpha = 255)
    {
        for (int i = -w; i <= w; i++)
        for (int j = -h; j <= h; j++)
            if (i * i * h * h + j * j * w * w <= w * w * h * h) Pixel(x + i, y + j, color, alpha);
    }

    private void Diamond(int x, int y, int w, int rgb, byte alpha = 255)
    {
        for (int i = -w; i <= w; i++)
        {
            int h = (w - Math.Abs(i)) / 2;
            for (int j = -h; j <= h; j++) Pixel(x + i, y + j, rgb, alpha);
        }
    }

    private void Block(int x, int y, int w, int height, int left, int right, int top)
    {
        for (int i = -w; i <= w; i++)
        {
            int edge = y + (w - Math.Abs(i)) / 2;
            Box(x + i, edge - height, 1, height + 1, i < 0 ? left : right);
        }
        Diamond(x, y - height, w, top);
    }

    private void Conifer(int x, int y, int scale)
    {
        Oval(x + 4, y, 11, 4, 0x18394a, 90);
        Box(x - 2, y - 13, 5, 13, Bark);
        for (int k = 0; k < 3; ++k)
        {
            int w = 11 - 2 * k, h = 10 + 4 * scale;
            for (int j = 0; j <= h; j++)
            {
                int span = w * j / h, v = y - h + j - 7 - k * 6;
                Box(x - span, v, span + 1, 1, k == 2 ? 0x62bd78 : 0x398e67);
                Box(x, v, span + 1, 1, k == 2 ? 0x329168 : 0x236954);
            }
        }
    }

    private void Oak(int x, int y)
    {
        Oval(x + 2, y, 11, 5, 0x18394a, 85);
        Box(x - 2, y - 13, 5, 13, Bark);
        Oval(x, y - 17, 11, 11, Leaf);
        Oval(x - 3, y - 21, 10, 9, 0x71af48);
        Oval(x - 5, y - 24, 6, 5, 0xa8d960);
        Box(x - 9, y - 25, 3, 2, 0xd0e770);
    }

    private void Windows(int y, int color, int height)
    {
        for (int i = -18; i <= 18; i += 6)
        {
            if (i == 0) continue;
            int top = y - Math.Abs(i) / 2;
            Box(i - 1, top, 4, height, Shade);
            Box(i - 1, top + 1, 3, height - 2, i < 0 ? color : 0x4092af);
        }
    }

    private void Street(int mask)
    {
        Diamond(0, 0, 33, 0xb2baaa);
        for (int y = -16; y <= 16; ++y)
        for (int x = -32; x <= 32; ++x)
        {
            int u = x + y * 2, v = y * 2 - x;
            int a = Math.Abs(u), b = Math.Abs(v);
            if (a > 32 || b > 32) continue;
            bool straight = a <= 17 && ((mask & (v >= 0 ? 2 : 8)) != 0 || b <= 17);
            bool cross = b <= 17 && ((mask & (u >= 0 ? 1 : 4)) != 0 || a <= 17);
            if (!straight && !cross) continue;
            bool stripe = (a <= 1 && b is >= 19 and <= 28) || (b <= 1 && a is >= 19 and <= 28);
            Pixel(x, y, stripe ? 0xf2dea1 : 0x526174);
        }
    }

    private void Cottage(bool blue)
    {
        Block(0, 0, 22, 18, 0xffe5ad, 0xda9982, Ivory);
        Windows(-2, 0x78c7d7, 8);
        Box(-4, 0, 6, 10, Bark);
        for (int j = 0; j <= 16; j++)
            Block(0, -18 - j, 25 - j, 1, 0x853f40, 0x843f4a, blue ? 0x388cac : 0xcb5044);
        for (int i = -24; i <= 24; i++)
        {
            int lower = -18 + (24 - Math.Abs(i)) / 2;
            int upper = -33 + Math.Max(0, Math.Abs(i) - 9);
            Box(i, upper, 1, lower - upper + 1, blue
                ? (i < 0 ? 0x55afd0 : 0x397494) : (i < 0 ? 0xf77b52 : 0xc34d46));
        }
        Block(8, -25, 4, 11, 0xffe6af, 0xb9755f, Ivory);
        Box(-9, -34, 19, 2, blue ? 0xa0e1dc : 0xffb464);
        Oval(-17, 4, 5, 4, Leaf); Oval(-18, 2, 4, 3, 0x86bc47);
    }

    private void Storefront()
    {
        Block(0, 0, 22, 22, 0xffba72, 0xd3684e, Ivory);
        Windows(-4, 0x6cc7d6, 11);
        Block(0, -20, 24, 4, 0xc94248, 0x8b3a45, 0xf36650);
        Diamond(0, -25, 19, 0xd94941);
        Block(0, -25, 9, 6, 0xffdb87, 0xef964e, Ivory);
        for (int i = -23; i <= 23; ++i)
            Box(i, -15 + (22 - Math.Abs(i)) / 2, 1, 6, (i + 24) % 8 < 4 ? 0xffefc2 : 0xef4c4b);
    }

    private void Apartments()
    {
        Block(0, 0, 23, 65, 0xf7d6a4, 0xb7887c, Ivory);
        for (int i = 0; i < 6; i++)
        {
            int y = -i * 10;
            Windows(y - 1, 0x76c3db, 7);
            for (int j = -23; j <= 23; j++)
                Box(j, y + 8 - Math.Abs(j) / 2, 1, 2, j < 0 ? Ivory : 0xd29d83);
        }
        Block(0, -64, 25, 4, 0xf2d8b2, 0xd49a7e, 0xffebc5);
        Diamond(0, -69, 21, 0x597a8c);
        Block(5, -70, 11, 5, 0x97b2bc, 0x658487, 0xdff0e2);
        Box(-7, -88, 2, 19, Shade); Box(-8, -88, 4, 3, 0xfa5249);
    }

    private void SolarField()
    {
        Diamond(0, 0, 29, 0x95ad92);
        for (int j = -1; j <= 1; j += 2)
        for (int i = -1; i <= 1; i += 2)
        {
            int x = (i - j) * 7, y = (i + j) * 4;
            Box(x - 1, y - 8, 3, 8, Shade);
            for (int k = 0; k < 10; k++)
            for (int u = 0; u < 14; u++) Pixel(x - 8 + u + k / 3, y - 13 - u / 2 + k,
                k is 0 or 5 or 9 || u % 6 == 0 ? 0xa6d6e3 : 0x396b9c);
        }
    }

    private void TownHall()
    {
        Block(0, 0, 30, 6, 0xffe6b3, 0xc4ae8f, Ivory);
        Block(0, -4, 23, 27, 0xffdfa0, 0xd2835d, 0xbc4b3f);
        Windows(-10, 0x6db6c9, 13);
        Block(0, -30, 26, 5, 0xf69043, 0xbc5640, 0xffb653);
        Block(0, -35, 13, 22, 0xffdfa0, 0xd2835d, 0xbe5547);
        Oval(-5, -43, 5, 6, Shade); Oval(-5, -43, 4, 5, Ivory);
        Box(-5, -46, 1, 4, Bark); Box(-5, -43, 3, 1, Bark);
        for (int j = 0; j < 15; j++) Diamond(0, -57 - j, 15 - j, j < 3 ? 0xb54139 : 0xf36944);
        Box(0, -83, 2, 14, Shade); Box(1, -83, 10, 6, 0xf4554b);
    }
}
