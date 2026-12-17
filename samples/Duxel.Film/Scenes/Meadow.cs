using System.Numerics;
using Duxel.Core;
using static System.MathF;

internal sealed partial class Pass
{
    private readonly record struct Reed(Vector2 Foot, float Height, float Bend, Vector3 Straw,
        float Angle, float Stiffness, bool Ear);
    private readonly List<Reed> _reeds = [];

    private static float Center(float y)
    {
        float v = y - 1575;
        float near = 548 - .36f * v - .00077f * v * v;
        float turn = 598 + 73 * Sin((y - 1398) * .036f) + (1480 - y) * .12f;
        return float.Lerp(turn, near, Smooth(1422, 1551, y));
    }

    private static float HalfWidth(float y)
    {
        float v = Max(0, y - 1235);
        return v * (.12f + .48f * Smooth(1214, 1570, y));
    }

    private float Edge(float x, float y)
    {
        float u = x - Center(y);
        float irregularity = Fbm(.017f * x, .032f * y) + .22f * Noise(.18f * x, .24f * y);
        return Abs(u) - HalfWidth(y) + irregularity * (4 + .022f * Max(0, y - 1270));
    }

    private float Crest(float x) => 1159 + 100 * Exp(-Sq((x - 642) / 288)) +
        15 * Sin(x * .009f + .82f) + 11 * Fbm(x * .0046f, 109);

    private Vector3 Straw(float x, float y)
    {
        float v = y + 19 * Fbm(.006f * x, .01f * y);
        float u = (y - 1185) * .00133f;
        float slope = v - 1198 - 138 * Sin(.0049f * x - .78f + y * .001f) +
            47 * Sin(.0081f * x - .003f * y);
        float wave = .43f + .31f * Cos(.027f * slope) + .13f * Cos(.052f * slope - .36f);
        float flow = Fbm(.0083f * x, slope * .012f);
        float crown = Smooth(122, 2, y - Crest(x));
        float rim = Smooth(157, 16, Abs(x - Center(y)) - HalfWidth(y));
        float sun = wave * .62f + .34f * flow + .53f * crown + .16f * rim + .14f - .46f * u;
        var green = Mix(0x141e22, 0x514532, .53f + .37f * flow - .31f * u);
        var gold = Mix(0x9e5623, 0xffbe47, .44f + .84f * sun);
        return Vector3.Lerp(green, gold, Sat(.12f + 1.03f * sun));
    }

    partial void Meadow(Random random)
    {
        Parallel.For(0, W, x =>
        {
            float ridge = Crest(x);
            for (int y = (int)ridge; y < H; y++)
            {
                var grass = Straw(x, y) * .62f;
                float delta = Edge(x, y);
                float n = Fbm(.033f * x, .081f * y) + .27f * Noise(.16f * x, .43f * y);
                float v = Smooth(1230, 1870, y);
                var dirt = Mix(0x3f3031, 0xc89159, .54f + .22f * n - .19f * v);
                dirt *= .64f + .36f * Smooth(8, 93, -delta) - .14f * Smooth(1570, 1920, y);
                float shadow = .19f + .24f * Smooth(1362, 1920, y);
                var soil = Vector3.Lerp(dirt, V(0x191b26), shadow);
                var rgb = Vector3.Lerp(soil, grass, Smooth(-8, 17, delta));
                _ground.Colors[y * W + x] = Ink(rgb * (1 + .061f * D(x, y)));
            }
        });

        // Broken stones nest into the soil, with a cooler shadow on their lower edge.
        for (int i = 0; i < 52000; i++)
        {
            float y = R(random, 1235, 1926), x = Center(y) + R(random, -1, 1) * HalfWidth(y);
            if (x < 0 || x >= W || y >= H) continue;
            float size = R(random, .17f, 1.21f) * (y - 1190) / 536;
            var p = new Vector2(x, y);
            float r = R(random);
            var rgb = Pixel(_ground.Colors[(int)y * W + (int)x]);
            if (r < .11f)
            {
                float w = R(random, 1.32f, 7) * size, h = R(random, 1.1f, 3.1f) * size;
                var top = p - new Vector2(.21f * w, h);
                _g.Ellipse(p + new Vector2(-1, 1) * size, new(w * 1.29f, h), C(0x1d1319, .31f));
                _g.Fill([p - new Vector2(w, 0), top, top + new Vector2(w, .23f * h),
                    p + new Vector2(w, 0), p + new Vector2(0, h * .62f)], Ink(rgb * R(random, .83f, 1.48f)));
                _g.Line(top, top + new Vector2(w, .24f * h), size * .73f, C(0xe3ba86, .42f));
            }
            else
            {
                var d = new Vector2(R(random, 1, 23), R(random, -5.2f, 2.4f)) * size;
                var bright = rgb * R(random, .48f, 1.84f);
                Mark(p, p + d * .53f + new Vector2(0, -size), p + d,
                    size * R(random, .52f, 2.44f), Ink(bright, .65f), Ink(bright, .05f), .67f, .72f);
            }
        }

        // Paint from back to front. A clump has a common bend, with individual split tips.
        for (int y = 1120; y <= 2070; y++)
        {
            float size = Smooth(1080, 1940, y);
            int count = (int)float.Lerp(172, 31, Sqrt(size));
            for (int i = 0; i < count; i++)
            {
                float x = R(random, -72, W + 123);
                if (y < Crest(x)) continue;
                float edge = Edge(x, y);
                if (edge < -11 * size) continue;
                float wind = .38f + .29f * Noise(x * .012f, y * .023f) + .18f * Sin(x * .016f + y * .034f);
                float h = (6 + 101 * size) * R(random, .46f, 1.43f) * (.62f + .4f * Smooth(-19, 21, edge));
                var tone = Straw(x, y);
                var root = new Vector2(x, y);
                float bend = -h * wind;
                for (int k = 0; k < 5; k++)
                {
                    var a = root + new Vector2(R(random, -1, 1) * h * .106f, R(random, -2, 3));
                    var b = a + new Vector2(bend * .18f, -.73f * h);
                    var c = a + new Vector2(bend + R(random, -.34f, .38f) * h, -h * R(random, .59f, 1.34f));
                    float brightness = R(random, .37f, 1.29f);
                    var color = tone * brightness + V(0x552d09) * R(random, .04f, .36f);
                    var tip = color * 1.29f + V(0xffb143) * R(random, .042f, .14f);
                    Mark(a, b, c, R(random, .56f, 1.78f) * (.89f + .044f * h),
                        Ink(color * .61f, .64f), Ink(tip, .91f), .96f, .37f);
                }
                if (R(random) > .827f || edge < 4)
                    _reeds.Add(new(root, h * R(random, .92f, 1.72f), bend, tone, R(random, 0, Tau),
                        R(random, .62f, 1.16f), R(random) < .19f));
            }
        }
    }

    private void Breeze(float t)
    {
        foreach (var stalk in _reeds)
        {
            float h = stalk.Height;
            var p = stalk.Foot;
            float phase = .014f * p.X + .019f * p.Y;
            float gust = _weather.Wind * (.67f * Sin(phase + 1.45f * t) +
                .44f * Sin(phase * .54f + .81f * t) + .18f * Sin(stalk.Angle + t * 2.34f));
            float angle = -.26f * gust + (stalk.Bend / h) * (.54f + .46f * _weather.Wind);
            float a = h * angle * stalk.Stiffness;
            var tip = p + new Vector2(a, -h + .38f * angle * a);
            var arc = p + new Vector2(.054f * a, -.74f * h);
            float highlight = Sat(.36f + .31f * gust + .42f * Sin(stalk.Angle));
            var color = stalk.Straw * (.75f + .48f * highlight);
            var yellow = Vector3.Lerp(color, V(0xffcc62), highlight * .39f);
            Mark(p, arc, tip, .69f + .022f * h, Ink(color * .56f, .73f), Ink(yellow, .9f), .87f, .22f);
            if (stalk.Ear && h > 25)
            {
                var tail = tip + Vector2.Normalize(tip - arc) * (.17f * h);
                Mark(tip, (tip + tail) / 2, tail, 1.6f + .018f * h, Ink(yellow, .79f), Ink(yellow * 1.26f, .86f));
            }
        }
    }
}
