using System.Numerics;
using Duxel.Core;
using static System.MathF;

internal sealed partial class Pass
{
    private const int Shore = 1078;
    private readonly List<(Vector2 Point, float Width, float Alpha)> _ripples = [];
    private readonly List<Vector2> _windows = [];

    partial void Valley(Random random)
    {
        // Each ridge has its own grain direction, scale, tree size and aerial perspective.
        Ridge(random, -1, 733, 1044, .39f, 49, 0x344968, 0x907e75, 11, 1);
        Ridge(random, 1, 487, 1061, .36f, 34, 0x354967, 0x806d68, 13, 2);
        Ridge(random, -1, 643, 1063, .35f, 34, 0x273c58, 0x666d6b, 12, 3);
        Ridge(random, 1, 532, 1073, .30f, 45, 0x20384e, 0x5c655f, 15, 4);
        Ridge(random, -1, 603, 1080, .29f, 32, 0x1e3747, 0x5a6b60, 17, 5);

        // A small settlement on the far shore. Warm window lights also mark its reflection.
        for (int i = 0; i < 60; i++)
        {
            float x = R(random, 487, 909);
            float y = R(random, 1057, 1079) - 9 * Sin(x * .034f);
            Cottage(x, Min(1076, y), R(random, 1.6f, 5.4f), false);
        }
        Cottage(766, 1051, 7, true);
        for (int i = 0; i < 168; i++)
        {
            float x = R(random, 413, 930);
            Pine(random, x, Shore + .4f, R(random, 3.3f, 13.9f), 0x263744, 0x575247);
        }
        for (int y = Shore; y < 1300; y++)
        {
            float depth = (y - Shore) / 222f;
            for (int x = 0; x < W; x++)
            {
                float ridge = Noise(x * .042f, y * .81f) + .64f * Noise(x * .11f, y * .43f);
                float mirror = 2 * Shore - y * 1.0f + (3 + 13 * depth) * ridge;
                var reflection = Pixel(_ground.Colors[W * Math.Min(Shore - 1, (int)mirror) + x]);
                float moon = Exp(-Sq((x - 796) / (28 + depth * 144))) * (.61f + .1f * ridge);
                var water = Mix(0x2b506c, 0x153448, depth) + V(0x677991) * (.68f * moon + .064f * ridge);
                water = Vector3.Lerp(water, reflection, .68f * Exp(-depth * 6.7f) + .08f);
                _ground.Colors[W * y + x] = Ink(water + new Vector3(1, 1, 1.5f) * D(x, y));
            }
        }
        for (int i = 0; i < 6700; i++)
        {
            var a = new Vector2(R(random, 348, 989), R(random, Shore, 1217));
            float width = R(random, 3, 18) * (1 + .01f * (a.Y - Shore));
            var b = a + new Vector2(width, R(random, -.84f, .84f));
            Mark(a, (a + b) / 2, b, R(random, .3f, 1.67f),
                C(i % 3 == 0 ? 0x112d40u : 0x84a9c0u, R(random, .03f, .24f)), C(0x947c65, 0));
        }
        for (int i = 0; i < 184; i++)
        {
            float y = R(random, Shore + 5, 1167), x = R(random, 631, 849);
            float opacity = Exp(-Sq((x - 803) / 39)) * R(random, .18f, .72f);
            _ripples.Add((new(x, y), R(random, 2, 19), opacity));
        }
        Ridge(random, 1, 827, 1107, .29f, 21, 0x152e3a, 0x4f6560, 24, 6);
        Ridge(random, -1, 567, 1141, .32f, 29, 0x112b3b, 0x435b53, 37, 7);
        Ridge(random, 1, 744, 1172, .37f, 30, 0x122b36, 0x526355, 33, 8);
        Ridge(random, -1, 432, 1187, .41f, 23, 0x122835, 0x465046, 57, 9);
        Ridge(random, 1, 630, 1242, .33f, 17, 0x0c2330, 0x3f5446, 48, 10);

        Pine(random, 26, 1285, 374, 0x06171e, 0x364036);
        Pine(random, 98, 1266, 294, 0x091b23, 0x444836);
        Pine(random, 161, 1241, 204, 0x10252b, 0x454833);
        Pine(random, 1034, 1294, 301, 0x081d27, 0x38473e);
        Pine(random, 1083, 1288, 356, 0x071922, 0x313e36);
    }

    // Direction selects the open end of the valley. A ridge tapers into a thin spit at its end.
    private void Ridge(Random r, int direction, int tip, int shore, float slope, float roughness,
        uint dark, uint gold, float trees, int seed)
    {
        var contour = new float[W];
        var baseLine = new float[W];
        for (int x = 0; x < W; x++)
        {
            float s = direction * (x - tip);
            float water = baseLine[x] = shore + (seed < 6 ? 0 : Smooth(0, 136, s) *
                (.14f * s + 13 * Fbm(x * .013f, seed + 84) + D(x, seed)));
            if (s < 0) { contour[x] = water; continue; }
            float roll = Smooth(2, 148, s) * Fbm(x * .008f, seed * 11) * roughness;
            float ridge = shore - Max(1, slope * s + roll) + D(x, seed) * 1.45f;
            contour[x] = ridge;
            for (int y = (int)ridge; y < water; y++)
            {
                float k = y - ridge, v = y + x * slope * direction + roll * .32f;
                float brush = Fbm(x * .009f, v * .024f);
                float field = Noise(x * .061f, .12f * v);
                float glow = Smooth(-.76f, 1.43f, brush + field * .21f) * (.44f + .36f * Exp(-k * .035f));
                var rgb = Mix(dark, gold, glow);
                float air = .43f * Smooth(158, 0, s) + .22f * Smooth(77, 0, shore - y);
                rgb = Vector3.Lerp(rgb, V(0x697984), air * Smooth(12, 1, seed));
                _ground.Colors[y * W + x] = Ink(rgb * (1 + .041f * D(x, y)));
            }
        }

        for (int i = 0; i < 5100; i++)
        {
            int x = r.Next(0, W);
            float y = R(r, contour[x], baseLine[x]);
            if (y + 1 > baseLine[x]) continue;
            float length = R(r, 2, 34);
            var p = new Vector2(x, y);
            var d = new Vector2(direction, -slope) * length;
            var color = Pixel(_ground.Colors[(int)y * W + x]) * R(r, .67f, 1.46f);
            Mark(p, p + d * .5f - new Vector2(0, R(r, 0, 2.5f)), p + d, R(r, .45f, 3.19f),
                Ink(color, .47f), Ink(color, .02f), .84f, .58f);
        }

        for (int j = 0; j < 3; j++)
        for (float at = 0; at < W; at += R(r, 1.3f, Max(2, .17f * trees)))
        {
            int x = (int)at;
            float s = direction * (x - tip);
            if (s < 6) continue;
            float y = float.Lerp(contour[x], baseLine[x], j * .34f + R(r, 0, .25f));
            float h = trees * R(r, .24f, 1.19f) * (.13f + .87f * Smooth(1, 270, s));
            if (h < 2) continue;
            if (h > 12) Pine(r, at, y, h, dark, gold);
            else Mark(new(at, y), new(at, y - h * .64f), new(at + .42f, y - h), h * .36f,
                C(dark, .43f), C(dark, .96f));
        }
    }

    private void Pine(Random r, float x, float y, float h, uint ink, uint edge)
    {
        float lean = R(r, -.034f, .034f) * h;
        var top = new Vector2(x + lean, y - h);
        var foot = new Vector2(x, y);
        Mark(foot, Vector2.Lerp(foot, top, .45f), top, Max(1, h * .041f), C(ink), C(ink));
        int steps = (int)Math.Clamp(h * .29f, 5, 62);
        float radius = R(r, .106f, .207f);
        for (int j = steps; j > 0; j--)
        {
            float t = j / (float)steps;
            var branch = Vector2.Lerp(top, foot, .88f * t);
            for (int sign = -1; sign <= 1; sign += 2)
            {
                float w = h * radius * (.052f + .92f * t) * R(r, .51f, 1.2f);
                var end = branch + new Vector2(sign * w, R(r, .36f, .95f) * w + .026f * h);
                var elbow = branch + new Vector2(sign * w * .6f, w * .77f + .017f * h);
                var tone = Mix(ink, edge, R(r) * (sign == 1 ? .43f : .21f) * (1 - .45f * t));
                Mark(branch, elbow, end, Max(1.16f, h * (.034f + .056f * t)), Ink(tone), Ink(tone), .91f);
                if (h < 56) continue;
                for (int k = 0; k < 11; k++)
                {
                    var a = Vector2.Lerp(branch, end, R(r, 0, .98f));
                    var b = a + new Vector2(sign * w * R(r, .05f, .28f), h * R(r, -.012f, .045f));
                    var color = Ink(Vector3.Lerp(tone, V(edge), R(r, .05f, .62f)), .69f);
                    Mark(a, Vector2.Lerp(a, b, .59f) + new Vector2(0, -h * .011f), b, h * .011f, Ink(tone), color);
                }
            }
        }
    }

    private void Cottage(float x, float y, float size, bool tower)
    {
        float h = size * (tower ? 3.1f : 1.18f);
        float w = size * 1.32f;
        _g.Rectangle(x - w, y - h, w * 2, h, C(0x3f3f4a));
        _g.Rectangle(x - w, y - h, w * .79f, h, C(0x73605a));
        _g.Fill([new(x - w * 1.32f, y - h), new(x, y - h - (tower ? size * 2.72f : w * .81f)),
            new(x + w * 1.32f, y - h)], C(0x262a3d));
        for (int j = -1; j <= 1; j++)
        {
            var p = new Vector2(x + j * w * .56f, y - h * .63f);
            _g.Rectangle(p.X, p.Y, size * .22f, size * .41f, C(0xffbc69, .88f));
            _g.Glow(p, new(size * 1.29f), C(0xff912a, .31f));
            if (j == 0) _windows.Add(p);
        }
    }

    private void Reflections(float t)
    {
        foreach (var (p, w, a) in _ripples)
        {
            float shift = Sin(.39f * p.Y - t * 2.4f + p.X * .027f);
            var start = p + new Vector2(2.1f * shift, .72f * shift);
            var d = new Vector2(w, 0);
            Mark(start, start + d / 2, start + d, 1.47f, C(0xffe6bc, a * (.47f + .39f * shift)), C(0xffefd2, 0));
        }
        foreach (var window in _windows)
            _g.Glow(window, new(7.1f), C(0xffb048, .29f + .08f * Sin(.07f * window.X + t * 1.72f)));
    }
}
