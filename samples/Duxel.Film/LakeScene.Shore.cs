using System.Numerics;
using Duxel.Core;
using Duxel.Game;
using static System.MathF;

internal sealed partial class LakeScene
{
    private static readonly uint[][] Ridges =
    [
        [0x526089, 0x394b75, 0x293e62, 0x1b314f, 0x0f223b],
        [0xbf7b8a, 0x985f79, 0x674e6f, 0x413b61, 0x1b2948],
        [0x7a97af, 0x577897, 0x3c6681, 0x234e66, 0x12354a]
    ];

    private float Summit(float x, int layer)
    {
        float fall = Sat(Abs(x - _sun.X) * 3);
        float hill = 0, weight = 1, scale = 4;
        for (int octave = 0; octave < 10; ++octave)
        {
            hill += weight * (2 * Noise(new(x * scale, layer * 56 + octave * 13 + 91 * (int)_light)) - 1);
            weight *= .57f;
            scale *= 2;
        }
        float amplitude = .25f + fall * .55f + .26f * Abs(hill) + .095f * hill;
        if (layer == 0)
        {
            float peak = _light switch
            {
                LakeLight.Moonlight => 82 * Ridge(.46f, .16f) + 94 * Ridge(.918f, .093f),
                LakeLight.Daybreak => 152 * Ridge(.295f, .21f) + 77 * Ridge(.85f, .1f),
                _ => 134 * Ridge(.51f, .113f) + 128 * Ridge(.887f, .122f)
            };
            return (219 * amplitude + peak) * (.62f + .38f * Smooth(0, .115f, Abs(x - _sun.X)));
        }
        float taper = layer switch
        {
            2 => Sat((x - _sun.X + .15f) * 3.8f),
            4 => Sat((_sun.X - x - .065f) * 3),
            _ => Sat((_sun.X + .08f - x) * 3.6f)
        };
        return (224 - layer * 40) * taper * amplitude;

        float Ridge(float center, float width) => Max(0, 1 - Abs(x - center) / width);
    }

    private void PaintShore()
    {
        var c = new FilmCanvas(_shore);
        _shore.Clear(default);
        for (int layer = 0; layer < 5; ++layer)
        {
            var tone = Rgb(Ridges[(int)_light][layer]);
            var snow = _light switch
            {
                LakeLight.Moonlight => new Vector3(.34f, .34f, .37f),
                LakeLight.Daybreak => new Vector3(.44f, .43f, .33f),
                _ => new Vector3(.57f, .49f, .37f)
            };
            var cliff = new float[Width];
            for (int i = 0; i < Width; i++) cliff[i] = Summit(i / (float)Width, layer);
            var seams = new float[Width];
            for (int y = Math.Max(0, Bank - (int)Ceiling(cliff.Max())); y < Bank; ++y)
            {
                var row = _shore.Colors.Slice(y * Width, Width);
                for (int x = 0; x < Width; ++x)
                {
                    float down = cliff[x] - (Bank - y);
                    Vector2 p = new(x + y * .32f, y + 56 * layer);
                    float grain = (Noise(p / 38) - .5f) * 29 + (Noise(p / 9) - .5f) * 6 + Noise(p) - .5f;
                    float sign = x < _sun.X * Width ? -1 : 1;
                    float s = Math.Clamp(x + sign * down * .53f + grain, 0, Width - 1);
                    int index = (int)s;
                    float rough = float.Lerp(cliff[index], cliff[Math.Min(index + 1, Width - 1)], s - index);
                    seams[x] = rough + grain + 3 * (Noise(p * .5f) - .5f);
                    if (down <= -1) continue;
                    float slope = Sat(.47f + sign * .075f * (seams[x] - seams[Math.Max(0, x - 2)]) + .34f * (Noise(p / 7) - .5f));
                    var rock = tone + new Vector3(.174f, .139f, .106f) * ((slope - .5f) * (1 - .2f * layer));
                    if (layer == 0)
                    {
                        float ice = Sat((Bank - y - 222 + grain + (Noise(p / 4) - .5f) * 35) / 57 + slope - .47f);
                        rock += snow * (ice * (.31f + .69f * slope));
                    }
                    rock += _blue * (Exp((y - Bank) / 44f) * (.6f - .1f * layer));
                    if (down >= 0) row[x] = Color(rock);
                    else
                    {
                        var old = UiOffscreenSurface.Unpack(row[x]);
                        row[x] = UiOffscreenSurface.Pack(old.W == 0 ? new Vector4(rock, 1 + down) : Vector4.Lerp(old, new(rock, 1), 1 + down));
                    }
                }
            }
            if (layer < 2) continue;
            for (int x = 0; x < Width; x += 2)
            {
                if (cliff[x] < 2) continue;
                Pine(x, Bank - cliff[x] + 3, Next(4, 4 + layer * 3), Color(tone * Next(.85f, 1.15f)));
            }
        }

        float chapel = Width * (_light switch { LakeLight.Moonlight => .858f, LakeLight.Daybreak => .776f, _ => .89f });
        float ground = chapel - 323;
        int start = (int)ground;
        var earth = Color(_light switch { LakeLight.Moonlight => 0x102239u, LakeLight.Daybreak => 0x23233bu, _ => 0x17393fu });
        float FloorY(float x) => Bank + 6 - Sat((x - ground) / 398) * (68 + 21 * Noise(new(x * .009f, 3)));
        for (int x = start; x < Width; ++x)
        {
            var y = FloorY(x);
            if (y >= Bank) continue;
            c.Line(new(x, y), new(x, Bank), 2, earth);
            if (x % 3 == 0) Pine(x, y + 3, Next(3, 34), earth);
        }
        for (int i = 0; i < 35; i++)
        {
            float x = Next(ground + 41, Width);
            if (Abs(x - chapel) < 40) continue;
            Pine(x, FloorY(x) + 11, Next(13, 55), earth);
        }
        for (int i = 0; i < 26; ++i)
        {
            float x = Next(ground + 55, Width);
            float y = Next(Min(Bank - 6, FloorY(x) + 10), Bank - 2);
            c.Glow(new(x, y), new(9, 7), Color(0xfdb866, .23f));
            c.Ellipse(new(x, y), new(1.9f, 1.4f), Color(0xffda8c, Next(.55f, 1)));
        }
        Chapel(c, chapel, FloorY(chapel) + 8, _light == LakeLight.Daybreak ? 75 : 47);

        void Pine(float x, float y, float size, UiColor ink)
        {
            float lean = x + size * Next(-.04f, .04f);
            c.Line(new(x, y), new(lean, y - size), Max(1, size * .026f), ink);
            int tiers = Math.Max(4, (int)(size / 4));
            for (int i = 0; i < tiers; ++i)
            {
                float k = (i + 1f) / tiers, w = size * k * Next(.11f, .225f);
                float bottom = y - size * (1 - k * .91f);
                c.Fill([new(lean, bottom - size * .27f), new(x - w, bottom), new(x, bottom - size * .042f), new(x + w, bottom)], ink);
            }
        }
    }

    private static void Chapel(FilmCanvas c, float x, float y, float scale)
    {
        c.Transform = Matrix3x2.CreateScale(scale) * Matrix3x2.CreateTranslation(x, y);
        var shade = Color(0x89544c);
        var sunlit = Color(0xeeae73);
        var roof = Color(0x29243d);
        var gold = Color(0xffec99);
        c.Fill([new(-.87f, 0), new(.46f, 0), new(.46f, -.5f), new(.14f, -.86f), new(-.87f, -.5f)], sunlit);
        c.Fill([new(-.2f, 0), new(.48f, 0), new(.48f, -.5f), new(.14f, -.86f), new(-.2f, -.5f)], shade);
        c.Fill([new(-1, -.46f), new(-.24f, -.46f), new(.14f, -.87f), new(-.69f, -.87f)], roof);
        c.Line(new(.14f, -.87f), new(.55f, -.46f), .044f, roof);
        for (int j = 0; j < 3; ++j)
        {
            float a = -.78f + j * .217f;
            c.Rectangle(a, -.32f, .1f, .24f, gold);
            c.Ellipse(new(a + .05f, -.32f), new(.05f, .068f), gold);
            c.Line(new(a + .05f, -.36f), new(a + .05f, -.07f), .014f, shade);
        }
        c.Rectangle(-.16f, -1.19f, .37f, .89f, sunlit);
        c.Rectangle(.02f, -1.19f, .19f, 1.19f, shade);
        c.Fill([new(-.22f, -1.13f), new(.254f, -1.13f), new(.02f, -1.91f)], roof);
        c.Fill([new(-.22f, -1.13f), new(0, -1.13f), new(.02f, -1.91f)], Color(0x715057));
        c.Rectangle(-.11f, -1.03f, .085f, .235f, gold);
        c.Rectangle(.07f, -1.03f, .085f, .235f, gold);
        c.Rectangle(-.01f, -.385f, .165f, .385f, gold);
        c.Line(new(.02f, -1.84f), new(.02f, -2.27f), .023f, gold);
        c.Line(new(-.09f, -2.16f), new(.135f, -2.16f), .023f, gold);
        c.Transform = Matrix3x2.Identity;
    }
}
