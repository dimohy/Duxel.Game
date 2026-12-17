using System.Numerics;
using Duxel.Core;
using static System.MathF;

internal sealed partial class LakeScene
{
    private const int N = 512;
    private static readonly float[] Samples = NoiseTable();
    private static readonly Vector2[] Directions = Enumerable.Range(0, 6).Select(i => new Vector2(.41f * Cos(73 * i), 1)).ToArray();

    private static float[] NoiseTable()
    {
        var rng = new Random(520);
        var table = new float[N * N];
        for (int i = 0; i < table.Length; i++) table[i] = rng.NextSingle();
        return table;
    }

    private static float NoiseCell(int x, int y) => Samples[(y & (N - 1)) * N + (x & (N - 1))];
    private static float Noise(Vector2 p)
    {
        int x = (int)Floor(p.X), y = (int)Floor(p.Y);
        var u = p.X - x;
        return float.Lerp(float.Lerp(NoiseCell(x, y), NoiseCell(x + 1, y), u),
            float.Lerp(NoiseCell(x, y + 1), NoiseCell(x + 1, y + 1), u), p.Y - y);
    }

    private static float Cloud(Vector2 uv)
    {
        float a = .5f, v = 0;
        for (int i = 0; i < 6; i++)
        {
            v += a * Noise(uv);
            uv = new(1.66f * uv.X - 1.19f * uv.Y, 1.19f * uv.X + 1.66f * uv.Y);
            a *= .51f;
        }
        return v;
    }

    private static float Star(Vector2 p, float t)
    {
        int i = (int)p.X, j = (int)p.Y;
        float light = NoiseCell(i + 40, j + 70);
        if (light < .865f) return 0;
        float x = (p.X - i - .1f - .8f * NoiseCell(i, j)) * Aspect;
        float y = p.Y - j - .1f - .8f * NoiseCell(j + 81, i);
        float distance = x * x + y * y;
        float strength = NoiseCell(j + 31, i + 32);
        return strength * strength * (Exp(-1650 * distance) + .092f * Exp(-103 * distance)) *
               (.68f + .32f * Sin(1000 * light + 2 * t));
    }

    private static float Shoulder(float x) => x < .82f ? x : 1 - .18f * Exp((.82f - x) / .18f);
    private static UiColor Develop(Vector3 rgb) => Color(new Vector3(Shoulder(rgb.X), Shoulder(rgb.Y), Shoulder(rgb.Z)));

    private void SkyLine(int y, float t, Vector2 cycle)
    {
        bool night = _light == LakeLight.Moonlight, pink = _light == LakeLight.Daybreak;
        float v = (y + .5f) / Height;
        float height = Sat((.575f - v) * 1.64f);
        var gradient = Vector3.Lerp(Vector3.Lerp(_haze, _blue, Smooth(0, .4f, height)), _zenith, Smooth(.23f, 1, height));
        var shift = new Vector2(.21f * Sin(t + .5f), .065f * Cos(t + .5f));
        var wind = new Vector2(.17f * Sin(t), .068f * Cos(t));
        var streak = new Vector2(.88f * Sin(t - .3f), .08f * Cos(t));
        var mist = Vector3.Lerp(_blue, _key, .55f);
        float near = Exp(-Abs(v - .546f) * 44);
        float orange = Exp(-Abs(v - .542f) * 18);
        var dst = _picture.Colors.Slice(y * Width, Width);
        var terrain = _shore.Colors.Slice(y * Width, Width);
        for (int x = 0; x < Width; ++x)
        {
            float u = (x + .5f) / Width;
            var offset = new Vector2((u - _sun.X) * Aspect, v - _sun.Y);
            float d = offset.Length();
            float l = Exp(-Max(0, d - .07f) * 3);
            Vector2 air = new(4.3f * u + 73 * (int)_light, 10 * v + 93);
            float silk = Cloud(air + wind);
            Vector3 color;
            if (terrain[x].Rgba >> 24 == 255) color = Vector3.Zero;
            else
            {
                var q = air * new Vector2(1.05f, 1.8f) + new Vector2(1.65f * silk) + shift;
                float body = Cloud(q + new Vector2(2, 5));
                float haze = Cloud(q * .4f + new Vector2(4 * silk));
                float density = Smooth(.48f, .73f, .61f * body + .39f * haze - .1f * l);
                color = gradient + _key * ((night ? .15f : pink ? .32f : .16f) * l);
                var reflected = Vector3.Lerp(new(.32f, .22f, .33f), new(1, .567f, .29f), Sqrt(l));
                var shade = color * .6f + Vector3.Lerp(new(.025f, .054f, .105f), reflected, night ? .12f : .37f);
                color = Vector3.Lerp(color, shade, density * .88f);
                float rim = Smooth(.43f, .58f, body) * (1 - Smooth(.55f, .67f, body));
                color += Vector3.Lerp(new(.16f, .21f, .37f), _key, l) * (rim * (night ? .12f : .39f) * (1 - density));
                color += new Vector3(.6f, .65f, .72f) * ((silk - .5f) * .11f);
                if (night)
                {
                    Vector2 p = new(u, v);
                    float dust = Cloud(p * new Vector2(8, 11) + new Vector2(2 * silk));
                    color += new Vector3(.175f, .185f, .24f) * (Smooth(.35f, .92f, dust) * Exp(-Abs(u + 1.15f * v - .63f) * 8));
                    float stars = Star(p * 33, t) + .9f * Star(p * 89, t) + .5f * Star(p * 157, t);
                    color += new Vector3(1, .94f, .735f) * (1.5f * stars * (1 - density) * Smooth(.24f, .72f, height));
                }
                color += _key * ((night ? .2f : pink ? .31f : .21f) * Exp(-d * 10) + .195f * Exp(-Abs(d - _radius) * 68));
                if (d <= _radius + .001f)
                {
                    var orb = night ? new Vector3(1, .928f, .737f) -
                        new Vector3(.13f, .155f, .155f) * Smooth(.33f, .7f, Cloud(offset * 79 + new Vector2(95))) :
                        new Vector3(1.08f, 1.04f, .806f);
                    color = Vector3.Lerp(orb, color, Smooth(_radius - .0015f, _radius + .001f, d));
                }
                float threads = Cloud(air * new Vector2(2.75f, 10) + streak + new Vector2(2 * silk));
                color = Vector3.Lerp(color, Vector3.Lerp(_haze, _key, .38f), .325f * Smooth(.57f, .78f, threads) * (1 - Smooth(.01f, .8f, height)));
            }
            var rock = UiOffscreenSurface.Unpack(terrain[x]);
            color = Vector3.Lerp(color, new(rock.X, rock.Y, rock.Z), rock.W);
            if (offset.Y > -.06f)
            {
                float angle = Atan2(offset.Y, offset.X);
                float a = Cloud(new(angle * 9, (int)_light * 5 + .25f * cycle.Y));
                float b = Cloud(new(angle * 23, .14f * cycle.X));
                float rays = a * a * a + b * b * b * b;
                color += _key * ((night ? .095f : .38f) * rays * Exp(-d * 1.65f) * Smooth(.04f, .13f, d) * Smooth(-.06f, .13f, offset.Y));
            }
            color += _key * (Exp(-d * 7.3f) * (night ? .115f : pink ? .19f : .12f));
            color += new Vector3(1, .41f, .105f) * (orange * Smooth(.64f, .88f, u) * (.04f + .2f * Smooth(.32f, .53f, color.X)) * (.84f + .16f * Sin(2 * t + u * 105)));
            if (near > .003f)
            {
                float fog = Cloud(new Vector2(u * 8 + .53f * cycle.Y, v * 60 + .12f * cycle.X + 55 * (int)_light) + new Vector2(.6f * silk));
                color = Vector3.Lerp(color, mist, Smooth(.3f, .62f, fog) * (night ? .17f : .32f) * near);
            }
            _sky[y * Width + x] = color;
            dst[x] = Develop(color);
        }
    }

    private Vector3 Reflection(float x, float y)
    {
        x = Math.Clamp(x * Width - .5f, 0, Width - 1);
        y = Math.Clamp(y * Height - .5f, 0, Bank - 1);
        int i = (int)x, j = (int)y;
        int next = Math.Min(i + 1, Width - 1), a = j * Width, b = Math.Min(j + 1, Bank - 1) * Width;
        return Vector3.Lerp(Vector3.Lerp(_sky[a + i], _sky[a + next], x - i),
            Vector3.Lerp(_sky[b + i], _sky[b + next], x - i), y - j);
    }

    private void LakeLine(int y, float t)
    {
        float distance = (y + .5f) / Height - Horizon, z = distance + .037f;
        float shimmer = Sin(t), band = .022f + .28f * distance;
        var flow = new Vector2(Cos(t), 1.2f * shimmer);
        var gold = _light == LakeLight.Moonlight ? new Vector3(.96f, .884f, .72f) : new Vector3(1, .72f, .4f);
        float shore = .09f * Exp(-distance * 38);
        var dst = _picture.Colors.Slice(y * Width, Width);
        for (int x = 0; x < Width; x++)
        {
            float u = (x + .5f) / Width;
            Vector2 p = new((u - .54f) * Aspect * 2.9f / z, 12 / z);
            float large = Noise(p + flow) - .5f, waves = 0, slope = 0, strength = .38f;
            float footprint = .094f * new Vector2(2.9f + Abs(p.X), p.Y).Length() / (Height * z);
            for (int i = 0; i < Directions.Length; i++)
            {
                float angle = Vector2.Dot(p, Directions[i]) + t * (i + 2) + large * (3 + 2 * i) + 3 * Noise(p * .12f);
                var (s, c) = SinCos(angle);
                float weight = strength * (1 - Smooth(.16f, .65f, footprint));
                waves += weight * s;
                slope += weight * c;
                p = p * 1.56f + new Vector2(8, -1);
                strength *= .8f;
                footprint *= 1.56f;
            }
            float glint = Noise(p * .4f + new Vector2(shimmer));
            float wave = waves * .68f + large * .42f + .09f * (glint - .5f);
            var sky = Reflection(u + .048f * z * wave, Horizon - Max(.0001f, distance * .92f + z * (.255f * wave + .1f * slope)));
            var water = Vector3.Lerp(sky * new Vector3(.92f, .977f, 1.03f), _deep, .12f + Min(.73f, distance * 1.15f + wave * .25f));
            float offset = Abs((u - _sun.X) * Aspect + wave * .04f) / band;
            float sparkle = Smooth(.28f, .69f, slope + .25f * wave + .12f * glint);
            water += gold * (.19f * Exp(-offset) + .8f * sparkle * Exp(-.5f * offset * offset) + .16f * Smooth(.82f, .95f, slope) + shore);
            water += new Vector3(.03f, .055f, .071f) * Smooth(.27f, .63f, wave);
            dst[x] = Develop(water);
        }
    }
}
