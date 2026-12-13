using Duxel.Core;
using Duxel.Game;

namespace Duxel.GameStudio;

/// <summary>Original pixel art. Four-pixel gutters keep bilinear filtering out of adjacent sprites.</summary>
internal sealed class GroveAtlas
{
    internal const int Cell = 56, Columns = 8, Rows = 4;
    private const int Width = Cell * Columns;
    private readonly byte[] _pixels = new byte[Width * Cell * Rows * 4];
    private int _index;
    private readonly SpriteRegion _atlas;
    public SpriteAnimation Walk { get; }
    public SpriteRegion Solid { get; }
    public SpriteRegion this[int frame] => _atlas.Cell(Columns, Rows, frame);

    public GroveAtlas(TextureStore store)
    {
        Scout(0); Scout(1); Scout(2);
        _index = 3; Beacon();
        _index = 4; Tree(false);
        _index = 5; Tree(true);
        _index = 6; Cabin();
        _index = 7; Boulder();
        _index = 8; Sign();
        _index = 9; Plants();
        _index = 10; Light();
        _index = 11; Oval(24, 25, 21, 10, 0x091D30, 105);
        _index = 12;
        for (int i = 23; i > 0; i--) Oval(24, 24, i, i, 0xffcf58, (byte)((24 - i) * (24 - i) * .25f));
        for (int i = 13; i <= 15; ++i) { _index = i; Tuft(i); }
        _index = 16; Bridge();
        _index = 17; Crate();
        // A white swatch lets tinted terrain, grass and bridges stay in painter order
        // without switching textures for every patch of grass.
        _index = 18; Box(20, 20, 8, 8, 0xffffff);
        var image = store.Add("Studio.Atlas", new(Width, Cell * Rows, _pixels));
        _atlas = new(image.TextureId);
        var center = this[18].Min;
        var uv = new UiVector2(center.X + .5f / Columns, center.Y + .5f / Rows);
        Solid = new(image.TextureId, uv, uv);
        Walk = new([this[0], this[1], this[0], this[2]], 9);
    }

    public SpriteRegion Get(string kind) => this[kind switch
    {
        "Scout" => 0, "Beacon" => 3, "Pine" => 4, "Maple" => 5, "Cabin" => 6,
        "Stone" => 7, "Sign" => 8, "Flower" => 9, "Spark" => 10, _ => 17
    }];

    private void Pixel(int x, int y, int rgb, byte alpha = 255)
    {
        if ((uint)x >= 48 || (uint)y >= 48) return;
        int o = 4 * (((_index / Columns * Cell) + 4 + y) * Width + _index % Columns * Cell + 4 + x);
        _pixels[o] = (byte)(rgb >> 16);
        _pixels[o + 1] = (byte)(rgb >> 8);
        _pixels[o + 2] = (byte)rgb;
        _pixels[o + 3] = alpha;
    }

    private void Box(int x, int y, int w, int h, int c)
    {
        for (int j = 0; j < h; j++)
        for (int i = 0; i < w; i++) Pixel(x + i, y + j, c);
    }

    private void Oval(int x, int y, int rx, int ry, int c, byte alpha = 255)
    {
        for (int j = -ry; j <= ry; j++)
        for (int i = -rx; i <= rx; i++)
            if (i * i * ry * ry + j * j * rx * rx <= rx * rx * ry * ry) Pixel(x + i, y + j, c, alpha);
    }

    private void Scout(int step)
    {
        _index = step;
        int y = step == 0 ? 1 : 0;
        const int ink = 0x16203b;
        Box(14, 35, 8, step == 1 ? 5 : 9, ink); Box(26, 35, 8, step == 2 ? 5 : 9, ink);
        Box(14, 39, 7, step == 1 ? 0 : 2, 0xbd6c42); Box(26, 39, 7, step == 2 ? 0 : 2, 0xbd6c42);
        Oval(23, 31 + y, 13, 9, ink); Box(14, 27 + y, 19, 9, 0x227e91);
        Box(18, 28 + y, 10, 8, 0x6be0d2); Box(19, 34 + y, 7, 2, 0xffdf77);
        Box(6, 24 + y, 12, 6, 0x952f45); Box(3, 27 + step, 9, 4, 0xff633e);
        Oval(24, 24 + y, 13, 6, ink); Oval(24, 24 + y, 12, 5, 0xe75044);
        Box(15, 23 + y, 14, 3, 0xff9957);
        Oval(24, 16 + y, 15, 12, ink); Box(12, 6 + y, 7, 9, ink); Box(29, 6 + y, 7, 9, ink);
        Oval(24, 15 + y, 13, 11, 0xe49e5d); Oval(23, 14 + y, 12, 10, 0xffecab);
        Box(14, 6 + y, 4, 6, 0xffecab); Box(30, 6 + y, 4, 6, 0xffecab);
        Oval(26, 18 + y, 10, 7, 0xfff4cf);
        Box(21, 15 + y, 3, 5, ink); Box(30, 15 + y, 3, 5, ink);
        Box(26, 20 + y, 3, 2, 0x953f41); Box(15, 19 + y, 4, 2, 0xff9363);
        Box(31, 30 + y, 7, 5, 0xffdfa0);
    }

    private void Tree(bool maple)
    {
        Box(20, 26, 9, 18, 0x422835); Box(22, 32, 4, 11, 0x995242); Box(18, 42, 14, 2, 0x492733);
        int shade = maple ? 0x922e48 : 0x13363f, dark = maple ? 0xbf4642 : 0x185253;
        int mid = maple ? 0xe76d41 : 0x23846e, bright = maple ? 0xffad4c : 0x5db579;
        int top = maple ? 0xffdb78 : 0xaadc7b;
        if (maple)
        {
            Oval(23, 26, 21, 13, shade);
            Oval(13, 20, 12, 13, dark); Oval(32, 21, 13, 12, dark);
            Oval(26, 14, 15, 11, mid); Oval(14, 18, 12, 10, mid); Oval(30, 24, 10, 7, mid);
            Oval(20, 11, 13, 8, bright); Oval(11, 16, 7, 7, bright); Oval(30, 13, 7, 6, bright);
        }
        else
        {
            for (int tier = 0; tier < 3; tier++)
            {
                int span = 21 - tier * 4;
                int baseY = 36 - tier * 9;
                for (int i = 0; i < 18; i++)
                {
                    int r = Math.Max(1, (18 - i) * span / 18);
                    int y = baseY - i;
                    Box(24 - r, y, 2 * r, 1, i < 4 ? shade : dark);
                    if (i > 2) Box(24 - r, y, r + r / 2, 1, mid);
                    if (i > 4) Box(24 - r, y, r / 2 + 1, 1, bright);
                }
            }
        }
        var random = new Random(119 + _index);
        for (int i = 0; i < 42; i++)
        {
            int y = random.Next(6, 33);
            int w = maple ? (y > 10 ? 16 : 9) : y / 2 + 1;
            int x = 23 + random.Next(-w, w);
            Box(x, y, random.Next(1, 4), 2, y < 14 && x < 24 ? top : x < 21 ? bright : dark);
        }
    }

    private void Cabin()
    {
        Box(5, 20, 38, 23, 0x32203b); Box(7, 26, 34, 14, 0xb65f3f);
        for (int r = 0; r < 4; r++) Box(7, 28 + 3 * r, 34, 1, 0x763747);
        Box(33, 3, 7, 16, 0x522944); Box(34, 5, 4, 10, 0x994b4e);
        for (int y = 3; y <= 26; y++)
        {
            int w = Math.Min(23, y - 1);
            Box(24 - w, y, w * 2, 1, 0x3b2440);
            if (w > 3 && y < 24) Box(27 - w, y, w * 2 - 6, 1, y % 4 == 0 ? 0x9b354c : 0xda4749);
            if (w > 3 && y < 23) Box(26 - w, y, w - 2, 1, y % 4 == 0 ? 0xc84442 : 0xff7244);
        }
        Oval(24, 16, 5, 5, 0x4d273e); Oval(24, 16, 3, 3, 0xffd672);
        Box(18, 27, 12, 16, 0x482644); Box(20, 28, 8, 14, 0x256068);
        Box(21, 29, 6, 6, 0x50a48d); Box(25, 36, 2, 2, 0xffe992);
        foreach (int x in new[] { 9, 31 })
        {
            Box(x - 1, 28, 10, 10, 0x49233a); Box(x, 29, 8, 7, 0xffba56);
            Box(x + 1, 29, 6, 6, 0xffee99); Box(x + 3, 29, 1, 7, 0x873b45); Box(x, 32, 8, 1, 0x873b45);
        }
        Box(16, 42, 16, 3, 0x864545); Box(15, 44, 18, 2, 0xd58c59);
    }

    private void Beacon()
    {
        Box(13, 38, 22, 6, 0x182f44); Box(16, 34, 16, 5, 0x54788a); Box(19, 29, 10, 6, 0xd49542);
        for (int y = -15; y <= 15; y++)
        {
            int w = 1 + (15 - Math.Abs(y)) * 2 / 3;
            Box(24 - w, 17 + y, w * 2, 1, 0xf78837);
            if (w > 1) Box(25 - w, 17 + y, w * 2 - 2, 1, 0xffda52);
            if (w > 3) Box(26 - w, 17 + y, w - 2, 1, 0xffffcd);
        }
    }

    private void Boulder()
    {
        Oval(24, 28, 21, 13, 0x1a3544); Oval(25, 24, 18, 13, 0x486880);
        Oval(20, 22, 14, 12, 0x83a2a6); Oval(18, 16, 10, 5, 0xc2d6bd);
        Box(12, 29, 8, 2, 0x648594); Box(30, 26, 6, 3, 0x34566e);
    }

    private void Sign()
    {
        Box(20, 8, 8, 36, 0x633843); Box(21, 9, 4, 34, 0xad603c);
        Box(4, 9, 31, 19, 0x5f3342); Box(5, 10, 30, 15, 0xf6aa4e);
        for (int i = 0; i < 9; i++) Box(34 + i, 9 + i, 1, 19 - i * 2, 0xf6aa4e);
        Box(12, 16, 18, 3, 0x763847);
        for (int i = 0; i < 7; i++) Box(24 + i, 11 + i, 1, 13 - i * 2, 0x763847);
    }

    private void Plants()
    {
        foreach (var (x, y) in new[] { (9, 27), (24, 16), (37, 29) })
        {
            Box(x - 2, y, 4, 43 - y, 0x175346); Oval(x - 4, y + 7, 6, 3, 0x87c564);
            Oval(x, y, 7, 7, 0xff9c81); Oval(x, y - 2, 6, 5, 0xffdfbf); Oval(x, y, 3, 3, 0xff902d);
        }
    }

    private void Light()
    {
        for (int i = -18; i <= 18; i++)
        {
            int w = 1 + (int)(13f / (Math.Abs(i) + 1));
            Box(24 - w, 24 + i, 2 * w, 1, 0xffffb0);
        }
    }

    private void Tuft(int variant)
    {
        for (int i = 0; i < 9; i++)
        {
            Box(24 - i, 32 - i, 3, 2, 0x327250); Box(25 + i, 32 - i * 2, 3, 3, 0x8eba60);
            Box(23, 32 - 2 * i, 2, 3, 0x609849);
        }
        if (variant > 13) Box(29, 14, 6, 6, variant == 15 ? 0xffe891 : 0xf99781);
    }

    private void Bridge()
    {
        Box(0, 0, 48, 48, 0x5e3440);
        for (int i = 0; i < 4; i++)
        {
            Box(i * 12 + 1, 1, 10, 46, i % 2 == 0 ? 0xcd7743 : 0xe5934d);
            Box(i * 12 + 1, 1, 2, 46, 0xffbf68); Box(i * 12 + 4, 4, 3, 3, 0x773a36);
        }
    }

    private void Crate()
    {
        Box(3, 3, 42, 42, 0x46223b); Box(5, 5, 38, 38, 0xe0823e); Box(8, 8, 32, 32, 0x854044);
        for (int i = 0; i < 30; i++) { Box(7 + i, 7 + i, 5, 5, 0xe99646); Box(36 - i, 7 + i, 5, 5, 0xe99646); }
        Box(5, 5, 38, 2, 0xffd369);
    }
}
