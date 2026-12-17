using System.Numerics;
using Duxel.Core;
using static System.MathF;

internal sealed partial class Pass
{
    private readonly record struct Summit(float X, float Y, float Left, float Right, float Drift);

    private void Mountains(Random random)
    {
        Range([new(28, 796, .6f, .9f, -.28f), new(138, 773, 1, .88f, -.26f),
            new(386, 714, .85f, .83f, .31f), new(482, 761, .97f, .76f, .41f),
            new(634, 798, .82f, .88f, .32f), new(680, 826, 1.2f, .85f, .24f),
            new(766, 759, .84f, 1.1f, -.3f), new(850, 798, .74f, 1, -.45f),
            new(985, 756, .78f, 1, -.37f)], .62f, 11);
        Range([new(-42, 738, .85f, .92f, .32f), new(49, 820, .92f, 1.04f, -.28f),
            new(173, 754, .8f, 1.32f, -.37f), new(221, 750, .99f, .79f, -.26f),
            new(287, 650, 1.08f, 1.31f, -.46f), new(317, 679, .74f, 1.14f, .41f),
            new(378, 769, .95f, .83f, .33f), new(432, 794, .89f, .91f, .24f),
            new(516, 825, 1.23f, .91f, .23f), new(575, 888, 1.13f, .76f, .18f),
            new(837, 880, .73f, .96f, -.35f), new(948, 792, .9f, .88f, -.29f),
            new(1012, 741, .81f, 1.05f, .24f), new(1062, 804, 1.17f, 1.13f, -.4f)], .13f, 38);

        // Follow the downhill flow with short, broken strokes picked from the lit and shaded rock.
        for (int i = 0; i < 74000; i++)
        {
            int x = random.Next(0, W), y = random.Next(650, 1065);
            float angle = _downhill[y * W + x];
            if (angle == 0) continue;
            var rgb = Pixel(_ground.Colors[y * W + x]);
            float l = R(random, 2.4f, 26) * Smooth(-.35f, .26f, Abs(angle));
            var d = Vector2.Normalize(new Vector2(angle, 1)) * l;
            var p = new Vector2(x, y);
            rgb *= R(random, .78f, 1.19f);
            Mark(p, p + d * .51f + new Vector2(R(random, -.53f, .53f), 0), p + d, R(random, .37f, 2.62f),
                Ink(rgb, R(random, .14f, .59f)), Ink(rgb, 0), .72f, .71f);
        }
    }

    private readonly float[] _downhill = new float[W * 1100];

    // Walk from the skyline toward the viewer. Each scan line is a folded height field.
    // Evaluate its two slopes for light and snow cover, then overpaint the preceding ridge.
    private void Range(Summit[] summits, float haze, int seed)
    {
        const int lines = 586;
        var elevation = new float[W * lines];
        Parallel.For(0, lines, j =>
        {
            float z = j * .94f;
            for (int i = 0; i < W; i++)
            {
                float warp = Smooth(0, 123, z) * (35 * Fbm(.0065f * i, z * .008f + 2 * seed) + .15f * z);
                float x = i + 13 * Fbm(.014f * i, z * .009f + seed) + 2.1f * Noise(.11f * i, z * .06f) + warp;
                float top = 1800;
                float drift = 0;
                foreach (var s in summits)
                {
                    float dx = x - s.X - s.Drift * z;
                    float y = s.Y + Abs(dx) * (dx < 0 ? s.Left : s.Right) + z * .84f;
                    if (y >= top) continue;
                    top = y;
                    drift = s.Drift;
                }
                float u = x - drift * z;
                float broad = Fbm(.021f * u + seed, .0071f * z);
                float crag = .8f - Abs(Fbm(.043f * u + 3.3f * broad, z * .013f + seed));
                float chips = Noise(.16f * u + 1.6f * crag, .061f * z) + .47f * Noise(.33f * u, .143f * z);
                elevation[j * W + i] = top + (29 * broad - 12 * crag + 2.8f * chips) *
                    (.51f + .49f * Smooth(0, 60, z)) + .63f * D(i, j);
            }
        });

        Parallel.For(0, W, x =>
        {
            int last = (int)elevation[x];
            for (int j = 1; j < lines - 2; j++)
            {
                int index = j * W + x;
                float h = elevation[index];
                if (h > 1096) break;
                int next = (int)elevation[index + W];
                int first = Math.Max(0, Math.Min(last, next));
                int until = Math.Min(1098, Math.Max(last, next));
                last = next;
                if (first == until) continue;
                float across = (elevation[index + Math.Min(3, W - 1 - x)] - elevation[index - Math.Min(3, x)]) / 6;
                float along = (elevation[index + W] - elevation[index - W]) * .5f;
                float nx = (elevation[index + Math.Min(13, W - 1 - x)] - elevation[index - Math.Min(13, x)]) / 26;
                float sun = .48f * nx + .52f * across + along * .13f;
                float light = Smooth(-.45f, 1.37f, sun);
                float altitude = h + .2f * j + 23 * Fbm(.039f * x, .022f * j + seed) + 27 * Abs(across) - 19 * along;
                float snow = Smooth(931, 845, altitude) * (.51f + .49f * Smooth(3.17f, 1, Abs(across)));
                float bounced = Sat(.48f + .14f * across + .09f * along);
                var rock = Vector3.Lerp(Mix(0x11243d, 0x3a4762, bounced),
                    Mix(0x645561, 0xb88971, bounced), light);
                var ice = Vector3.Lerp(Mix(0x536888, 0xa0bbd3, bounced),
                    Mix(0xeda678, 0xffefd3, bounced), light);
                float dust = Smooth(1013, 661, h);
                var pigment = Vector3.Lerp(rock, ice, snow) * (.7f + .34f * dust);
                var air = Mix(0x667d97, 0xc49c93, Smooth(746, 997, h) * haze);
                pigment = Vector3.Lerp(pigment, air, haze + (1 - haze) * .73f * Smooth(842, 1100, h));
                for (int y = first; y <= until; y++)
                {
                    int p = y * W + x;
                    _ground.Colors[p] = Ink(pigment * (1 + .036f * D(x, y)));
                    _downhill[p] = Math.Clamp(.67f * nx + .12f * across, -1.52f, 1.52f);
                }
            }
        });
    }
}
