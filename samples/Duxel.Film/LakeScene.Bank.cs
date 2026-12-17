using System.Numerics;
using Duxel.Core;
using Duxel.Game;
using static System.MathF;

internal sealed partial class LakeScene
{
    private float Ground(float x) => _light switch
    {
        LakeLight.Moonlight => x < 490 ? 959 + x * .41f : 851 + Max(0, 1475 - x) * .46f + Max(0, x - 1602) * .41f +
                              11 * Noise(new(x * .028f, 11)) + 3 * NoiseCell((int)x, 71),
        LakeLight.Daybreak => 950 + Min(x, Width - x) * .62f,
        _ => 868 + 159 * Sin(x * .00225f + .09f) + 27 * Sin(x * .0063f)
    };

    private void DrawBank(float t)
    {
        var c = _canvas;
        if (_light == LakeLight.Daybreak)
        {
            for (int i = 0; i < 6; ++i)
            {
                float x = 798 + 118 * Sin(t + .06f * i) + (i - 3) * 21;
                float y = 376 + Abs(i - 3) * 8 + 19 * Cos(t * 2 + .22f * i);
                float rise = 3.1f * Sin(14 * t + i * 3.71f);
                var bird = Color(0x32243b, .72f);
                c.Line(new(x - 6, y - 2 - rise), new(x, y), 1.7f, bird);
                c.Line(new(x, y), new(x + 6, y - 2 - rise), 1.7f, bird);
            }
        }
        else
        {
            for (int i = 0; i < 23; ++i)
            {
                float x = NoiseCell(i, 81) * Width + 48 * Sin(t + i * 3.12f) + 27 * Sin(2 * t + i);
                float y = 603 + 415 * NoiseCell(85, i) + 28 * Cos(2 * t - i * 1.3f);
                float power = .59f + .38f * Sin(3 * t + i * 36.75f);
                c.Glow(new(x, y), new(37), Color(0xffde70, power * .22f));
                c.Glow(new(x, y), new(10), Color(0xffe8a0, power * .64f));
                c.Ellipse(new(x, y), new(2.16f), Color(0xffefac, power));
            }
        }

        for (int x = 0; x < Width; ++x)
        {
            float floor = Ground(x);
            var soil = _light switch
            {
                LakeLight.Moonlight => Rgb(0x0b0c13),
                LakeLight.Daybreak => Rgb(0x181323),
                _ => Rgb(0x173736)
            };
            for (int y = (int)floor; y < Height; y++)
            {
                float grain = NoiseCell(x, y);
                float pebble = Noise(new Vector2(x, y) * .045f);
                float rim = Exp(-(y - floor) * .024f);
                var color = soil * (.61f + .45f * grain + pebble * .68f);
                if (_light == LakeLight.Moonlight)
                {
                    float lamp = Exp(-Abs(x - 1538) * .0078f) * (rim + .26f);
                    float lit = (.15f + .68f * (1 - Smooth(15, 39, y - floor + pebble * 14))) *
                        (.36f + .52f * (grain + .5f * Noise(new(x * .22f, y * .22f)) + .34f * pebble));
                    color += new Vector3(1, .46f, .126f) * (lamp * lit * (.92f + .08f * Sin(7 * t)));
                }
                else if (_light == LakeLight.Morning) color += new Vector3(.14f, .19f, .06f) * (rim * pebble);
                _picture.Colors[y * Width + x] = Color(color);
            }
        }
        if (_light == LakeLight.Moonlight) Lantern(t);
    }

    private void Glass(float swaying, float flicker)
    {
        for (int y = -150; y <= 148; y++)
        {
            var row = _picture.Colors.Slice((744 + y) * Width + 1537 - 154, 309);
            for (int x = -154; x <= 154; x++)
            {
                int a = Math.Abs(x);
                var src = UiOffscreenSurface.Unpack(row[x + 154]);
                var hue = new Vector3(src.X, src.Y, src.Z);
                float d = Sqrt(x * x + (y - 6) * (y - 6));
                if (a < 49 && y is > -60 and < 78)
                {
                    float wall = 47 - .0013f * (y - 19) * (y - 19);
                    float warmth = .69f * Exp(-Abs(wall - a - 7) * .28f) + .25f * Exp(-Abs(wall - a - 16) * .86f);
                    hue *= 1 - .41f * Smooth(0, 54, a);
                    hue += new Vector3(.86f, .52f, .2f) * (warmth * (1 - Smooth(28, 78, Abs(y))));
                    hue += new Vector3(.49f, .67f, .87f) * (.65f * Exp(-Abs(wall - a - 3) * 1.27f));
                    hue += new Vector3(1, .84f, .49f) * (.5f * Exp(-Abs(y - 59 + .003f * x * x) * .79f));
                    var shape = new Vector2((x - swaying * .36f + .042f * y * swaying) / (9 + .24f * Math.Clamp(y, -18, 13)), (y - 5) / (23 + 19 * flicker));
                    hue += new Vector3(1, .88f, .62f) * (1.24f * Exp(-shape.LengthSquared()));
                }
                else if (a < 63 && (y is >= -130 and <= -63 or >= 78 and <= 119 || (a > 48 && y is > -61 and < 78)))
                {
                    float brushed = .76f + .16f * Cos(x * .16f) + .08f * Cos(x * .63f);
                    hue *= brushed;
                    float flash = Exp(-Abs(x + 33) * .31f) + .66f * Exp(-Abs(x - 26) * .46f);
                    hue += new Vector3(.51f, .34f, .12f) * (flash * (.59f + .41f * Cos(1.27f * y)));
                }
                float haze = Max(0, Exp(-d * .023f) - .033f);
                hue += new Vector3(1, .48f, .16f) * ((.71f + flicker) * haze);
                row[x + 154] = Develop(hue);
            }
        }
    }

    private void Lantern(float t)
    {
        var c = _canvas;
        c.Transform = Matrix3x2.CreateTranslation(1537, 744);
        float flicker = Sin(7 * t) * .052f + Cos(11 * t) * .043f;
        float swaying = 3.4f * Sin(5 * t) + 2.6f * Cos(9 * t);
        var patina = Color(0x341913);
        var glint = Color(0xf1b96f);
        var gold = Color(0xb5682f);
        var wire = new FilmPath().MoveTo(new(-43, -73)).CubicTo(new(-95, -203), new(96, -203), new(43, -73));
        c.Glow(new(0, 17), new(281, 302), Color(0xfba239, .24f + flicker * .28f));
        c.Stroke(wire, 8, patina);
        c.Stroke(wire, 2, gold);
        c.Ellipse(new(0, -116), new(29, 24), patina);
        c.Ellipse(new(0, -116), new(28, 21), gold, 3);
        c.Rectangle(-42, -128, 84, 26, patina);
        for (int i = -4; i <= 4; ++i)
        {
            float x = i * 8.3f;
            c.Ellipse(new(x, -117), new(2.2f, 6), Color(0xefaf56, .56f + .25f * Cos(i * .48f)));
        }
        c.Fill([new(-61, -76), new(-30, -106), new(30, -106), new(61, -76)],
            new(-59, -76), new(42, -88), Color(0x341d18), Color(0xad5c2c));
        var glass = new Vector2[] { new(-52, -67), new(52, -67), new(58, 84), new(-58, 84) };
        c.Fill(glass, new(0, -68), new(0, 80), Color(0x643422, .94f), Color(0xf69e3c, .85f));
        for (int s = -1; s <= 1; s += 2)
        {
            c.Line(new(51 * s, -65), new(57 * s, 86), 10, patina);
            c.Line(new(48 * s, -65), new(54 * s, 86), 2.5f, glint);
            c.Ellipse(new(56 * s, -72), new(8), patina);
            c.Ellipse(new(55 * s, -74), new(4), gold);
            c.Line(new(51 * s, -51), new(-54 * s, 75), 1.1f, Color(0x53231a, .35f));
        }
        c.Glow(new(0, 12), new(101, 142), Color(0xffb329, .84f + flicker));
        c.Rectangle(-18, 25, 36, 58, Color(0xe38836));
        c.Ellipse(new(0, 26), new(21, 5), Color(0xffce67));
        c.Line(new(0, 27), new(0, 16), 3, patina);
        c.Glow(new(0, 9), new(63, 80), Color(0xffef7a, .87f + flicker));
        c.Fill([new(-9, 11), new(swaying - 4, -7), new(swaying, -26), new(8, 7), new(6, 18), new(-6, 18)],
            new(0, 15), new(0, -21), Color(0xffef83), Color(0xffffec));
        c.Ellipse(new(0, 9), new(7, 14), Color(0xffffdd));
        Rim(-109, 39, 7);
        Rim(-76, 62, 10);
        Rim(-63, 57, 6);
        Rim(82, 64, 10);
        Rim(99, 58, 17);
        Rim(115, 66, 10);
        c.Transform = Matrix3x2.Identity;
        c.Ellipse(new(1538, 866), new(68, 9), Color(0x1c100d, .57f));
        Glass(swaying, flicker);

        void Rim(float y, float width, float h)
        {
            c.Fill([new(-width, y - h / 2), new(width, y - h / 2), new(width, y + h / 2), new(-width, y + h / 2)],
                new(-width, y), new(width, y), patina, gold);
            c.Ellipse(new(0, y - h * .4f), new(width, 5), patina);
            c.Ellipse(new(0, y), new(width, 5), gold, 1.7f);
            c.Line(new(-.57f * width, y - 2), new(.43f * width, y - 2), 1.3f, glint);
        }
    }
}
