using System.Numerics;
using Duxel.Core;
using static System.MathF;

internal sealed partial class Pass
{
    private readonly List<(Vector2 Spot, float Size, float Phase)> _stars = [];

    private void Sky(Random random)
    {
        var moon = new Vector2(822, 211);
        Parallel.For(0, 1090, y =>
        {
            var row = _ground.Colors.Slice(W * y, W);
            for (int x = 0; x < W; x++)
            {
                float streak = y - 134 + x * .48f - 63 * Sin(x * .0039f);
                float cloud = Fbm(.0038f * x, .0094f * streak);
                float dust = Exp(-Sq((streak - 60 + cloud * 43) / 146));
                float d = Vector2.Distance(moon, new(x, y));
                float horizontal = (x - 610) / 700f;
                float v = y + cloud * 6 - 40 * Sq(horizontal);
                var rgb = Mix(0x040e26, 0x0e3259, Smooth(0, 890, v));
                rgb = Vector3.Lerp(rgb, V(0x477392), Smooth(509, 951, v) * .92f);
                rgb = Vector3.Lerp(rgb, V(0xd4ada1), Smooth(766, 1031, v) * .94f);
                rgb += new Vector3(12, 16, 19) * dust * Sat(.43f + .59f * cloud);
                float glow = 0;
                for (int k = 0; k < 9 && d < 250; k++)
                {
                    var a = 1.03f + .27f * k;
                    var sample = moon + 32 * new Vector2(Cos(a), Sin(a));
                    glow += Exp(-Vector2.Distance(sample, new(x, y)) / 21);
                }
                rgb += new Vector3(28, 34, 41) * Exp(-d / 129) + V(0x1a160f) * glow;
                float f = (x - 486) * .0018f;
                float grain = Noise(x * .057f, y * .13f + 21 * f * f + cloud);
                rgb += new Vector3(.78f, 1, 1.11f) * (1.52f * D(x, y) + 1.17f * grain + 2.41f * cloud);
                row[x] = Ink(rgb);
            }
        });

        // Long curved dry marks and finer adjacent hairs follow a common sweep.
        for (int i = 0; i < 56000; i++)
        {
            float x = R(random, -95, W + 38), y = R(random, -30, 945);
            var a = new Vector2(x, y);
            float vx = x - 404 + Noise(x * .003f, y * .002f) * 47, vy = y + 287;
            float k = R(random, 4, 71) / Sqrt(vx * vx + vy * vy);
            var b = new Vector2(k * vy, -k * vx);
            float factor = R(random) * (.061f + Smooth(360, 805, y) * .035f);
            var tint = R(random) < .42f ? 0x010818u : 0x6395b3u;
            Mark(a, a + b * .5f, a + b + new Vector2(.25f, -k * k * vy * .5f),
                R(random, .37f, 2.45f), C(tint, factor), C(tint, .22f * factor), .72f, .54f);
        }

        for (int i = 0; i < 4200; i++)
        {
            float x = R(random, 1, W - 1), y = R(random, 0, 799);
            var p = new Vector2(x, y);
            float formation = y + x * .48f - 63 * Sin(x * .0039f);
            float brightness = R(random) * R(random) * Smooth(834, 506, y);
            if (i >= 1600 && Abs(formation - 190) > R(random, 0, 194)) continue;
            if (Vector2.DistanceSquared(moon, p) < 54 * 54) continue;
            float size = .37f + brightness * 1.08f;
            if (i < 63 && Abs(y - 390) > 87)
            {
                _stars.Add((p, R(random, 1.3f, 2.75f), R(random, 0, Tau)));
                continue;
            }
            var tint = R(random) < .4f ? 0xffeacbu : 0xc3e5ffu;
            if (size > 1) _g.Glow(p, new(size * 5), C(tint, brightness * .15f));
            _g.Ellipse(p, new(size * .83f, size), C(tint, (.14f + brightness) * .83f));
        }

        // A crescent is the difference of two circles. Leave the cut-out transparent to the painted sky.
        for (int y = (int)moon.Y - 45; y <= moon.Y + 45; y++)
        for (int x = (int)moon.X - 45; x <= moon.X + 45; x++)
        {
            var v = new Vector2(x + .5f, y + .5f) - moon;
            float mask = Sat(43.7f - v.Length()) * Sat((v - new Vector2(14, -12)).Length() - 41.8f);
            if (mask == 0) continue;
            ref var pixel = ref _ground.Colors[y * W + x];
            var light = Mix(0xfffbd9, 0xffdfa1, .36f + v.X / 80 + Noise(x * .14f, y * .1f) * .18f);
            pixel = Ink(Vector3.Lerp(Pixel(pixel), light, mask));
        }
        _g.Glow(moon + new Vector2(-21, 21), new(78), C(0xffd580, .1f));
    }

    private void Night(float t)
    {
        foreach (var (p, r, phase) in _stars)
        {
            float k = .68f + .24f * Sin(phase + t * 1.4f) + .08f * Sin(t * 3 + 2 * phase);
            _g.Glow(p, new(6.1f * r), C(0xa2d7ff, .26f * k));
            _g.Ellipse(p, new(r * .67f), C(0xfff9e3, k));
            if (r < 2.14f) continue;
            var tip = C(0xffecc4, .72f * k);
            var end = C(0xffedca, 0);
            for (int sign = -1; sign <= 1; sign += 2)
            {
                _g.Line(p, p + new Vector2(0, sign * 1.55f * r), 1.03f, C(0xfff6de, .44f * k));
                var v = new Vector2(0, sign * r * (4 + k * 1.7f));
                Mark(p, p + v / 2, p + v, 1.94f, tip, end);
                v = new Vector2(v.Y * .69f, 0);
                Mark(p, p + v / 2, p + v, 1.57f, tip, end);
            }
        }
        float u = (t - 6.4f) / 1.62f;
        if (u is > 0 and < 1)
        {
            var p = Vector2.Lerp(new(908, 51), new(206, 606), u);
            var tail = p + new Vector2(182, -144) * Smooth(0, .36f, u);
            float a = Smooth(0, .14f, u) * Smooth(1, .51f, u);
            Mark(p, (p + tail) / 2, tail, 3.1f, C(0xfff8dc, .93f * a), C(0xdfeeef, 0));
            Mark(p, (p + tail) / 2, tail, 11, C(0xc5f9ff, .17f * a), C(0xffffff, 0));
            _g.Glow(p, new(17), C(0xffecad, .52f * a));
        }
    }
}
