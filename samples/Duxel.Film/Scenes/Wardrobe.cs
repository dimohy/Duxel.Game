using System.Numerics;
using Duxel.Game;
using static Duxel.Game.FilmMeshBuilder;
using static System.MathF;

internal sealed partial class Pass
{
    private void Satchel(Vector3 waist, Vector3 chest, float phase)
    {
        var p = waist - .126f * _walker.Pelvis +
            new Vector3(-.015f * Cos(phase), -.155f + .015f * Sin(phase * 2 - 1.16f), .202f);
        var top = chest + .118f * _walker.Shoulders + new Vector3(0, -.028f, .096f);
        _mesh.Material = FilmMaterial.Leather;
        Vector3 Strap(float u, float v) => Bezier(top, top + new Vector3(.012f, -.062f, .05f),
                waist + new Vector3(-.082f, .086f, .173f), p + Y * .063f, v) +
            new Vector3(.027f, -.018f, .003f) * (u - .5f);
        _mesh.Patch(25, 5, Strap, 0x6b3421, closed: false);
        _mesh.Sweep(v => Strap(.11f, v), _ => new(.0018f), Brass, 27, 5);
        _mesh.Sweep(v => Strap(.89f, v), _ => new(.0018f), Brass, 27, 5);

        var swivel = Matrix4x4.CreateRotationZ(-.048f + .068f * Sin(phase - .53f)) *
            Matrix4x4.CreateRotationY(-.157f - .47f * _walker.Pelvis.Z);
        float Round(float v) => CopySign(Pow(Abs(v), .42f), v);
        Vector3 Bag(float u, float v)
        {
            float height = (v - .5f) * PI * .9999f;
            float w = Round(Cos(height));
            return p + Vector3.TransformNormal(new Vector3(.119f * Round(Sin(u)) * w, .093f * Round(Sin(height)),
                .064f * Round(Cos(u)) * w), swivel);
        }
        _mesh.Patch(28, 36, Bag, 0x73391f);
        _mesh.Patch(19, 23, (u, v) => Bag(float.Lerp(-1.23f, 1.23f, u), .46f + .47f * v + .053f * Cos(u * Tau)) +
            new Vector3(0, .002f, .005f), 0x9c5028, closed: false);
        _mesh.Sweep(u => Bag(float.Lerp(-1.22f, 1.22f, u), .46f + .053f * Cos(u * Tau)) + Z * .007f,
            _ => new(.002f), Brass, 27, 5);
        _mesh.Material = FilmMaterial.Metal;
        var button = p + Vector3.TransformNormal(Z * .071f, swivel);
        Loop(button, .017f, .005f, Brass, true);
        _mesh.Oval(button + .004f * Z, new(.009f), Seam, 0, 7, 11);
    }

    private void Mantle(Vector3 neck, float phase)
    {
        _mesh.Material = FilmMaterial.Fabric;
        var across = _walker.Shoulders;
        var back = Vector3.Normalize(Vector3.Cross(across, Y));
        Vector3 Cloth(float u, float v)
        {
            float s = Sin(u), c = Cos(u);
            float folds = .008f * Sin(u * 9 + 1.7f * v) + .006f * Sin(u * 18 - .7f * Sin(phase));
            float span = .102f + .24f * Pow(v, .774f) + folds;
            float drop = .191f * (1 - .32f * s * s) * v * v + .047f * v;
            float cap = (.022f + .056f * s * s) * (1 - Smooth(.39f, .94f, v));
            return neck + across * (s * span) +
                Y * (.001f + cap - drop - .011f * Sin(u * 3 + .34f * Sin(phase - 1)) * v) +
                back * (.015f + c * (.085f + .137f * v + folds) + .017f * v * s * Sin(phase - 1.9f));
        }
        _mesh.Patch(28, 86, Cloth, _coat, (u, v) => 1.07f + .07f * Sin(9 * u + v));
        _mesh.Patch(2, 88, (u, v) => Cloth(u, .942f + .021f * v) + .002f * new Vector3(Sin(u), 0, Cos(u)),
            Seam);
        _mesh.Sweep(v => Cloth(v * Tau, .998f), _ => new(.004f), 0x162936, 90, 6);
    }

    private void Head(Vector3 neck, float time, float phase, float turn)
    {
        _mesh.Material = FilmMaterial.Skin;
        _mesh.Sweep(v => neck + Y * (.136f * v), _ => new(.052f), 0xca855e, 12, 22);
        var tilt = Matrix4x4.CreateRotationX(-.342f * turn - .048f + .024f * Sin(phase)) *
            Matrix4x4.CreateRotationY(-.168f - 1.144f * turn - .043f * Sin(phase + .35f));
        var head = _walker.Head + new Vector3(.018f * turn, .061f, -.012f);
        Vector3 P(float x, float y, float z) => head + Vector3.TransformNormal(new(x, y, z), tilt);
        Vector3 Local(Vector3 v) => P(v.X, v.Y, v.Z);
        void Ball(Vector3 pos, Vector3 radii, uint color) => _mesh.Patch(16, 24, (u, v) =>
        {
            float a = (v - .5f) * (PI - .002f);
            return Local(pos + radii * new Vector3(Sin(u) * Cos(a), Sin(a), Cos(u) * Cos(a)));
        }, color);
        _mesh.Patch(22, 36, (u, v) =>
        {
            float a = (v - .5f) * (PI - .003f);
            float h = Sin(a), r = Cos(a), chin = Smooth(-.26f, -.96f, h);
            return P((.092f - .02f * chin) * Sin(u) * r, .118f * h,
                (.1f * r * Cos(u) - .039f * chin) - .006f);
        }, 0xf5af7f);
        // Fit the eyelids to the cheek surface. The eyes lead the head towards the fox.
        float Blink(float at) => Smooth(.115f, .016f, Abs(time - at));
        float open = 1 - Max(Max(Blink(1.39f), Blink(3.55f)), Max(Blink(6.55f), Blink(9.08f)));
        float gaze = Smooth(3.02f, 4.25f, time) * Smooth(7.02f, 5.6f, time);
        Ball(new(0, -.015f, -.103f), new(.009f, .018f, .014f), 0xee996b);
        Ball(new(0, -.027f, -.108f), new(.010f, .007f, .009f), 0xfaac7e);
        _mesh.Sweep(v =>
        {
            float x = v * 2 - 1;
            return P(.0195f * x, -.049f + (.0021f + .005f * gaze) * x * x, -.101f + .0021f * x * x);
        }, v => new(.0014f + .002f * Sin(v * PI)), 0xa84740, 18, 6);

        for (int s = -1; s <= 1; s += 2)
        {
            _mesh.Material = FilmMaterial.Skin;
            Ball(new(s * .087f, -.012f, .003f), new(.011f, .024f, .015f), 0xea996b);
            _mesh.Material = FilmMaterial.Metal;
            _mesh.Oval(P(.094f * s, -.038f, .005f), new(.0063f, .011f, .0063f), Seam, 0, 9, 11);
            Vector3 Eye(float u, float y, float depth)
            {
                float x = .016f + .044f * u;
                float z = -.006f - .1f * Sqrt(1 - Sq(x / .092f) - Sq(y / .118f));
                return P(s * x, y, z - depth);
            }
            float Low(float u) => .001f * u - (.005f + .002f * open) * Sin(u * PI) - .0014f;
            float High(float u) => Low(u) + .016f * open * Sin(u * PI);
            _mesh.Material = FilmMaterial.Matte;
            if (open > .05f)
            {
                _mesh.Patch(5, 22, (u, v) => Eye(u, float.Lerp(Low(u), High(u), v), .0007f), 0xffe9cd, closed: false);
                float center = .47f + s * (.088f * gaze - .03f);
                void Iris(float r, float lift, uint color) => _mesh.Patch(6, 18, (u, v) =>
                {
                    float a = (u - .5f) * PI;
                    float x = center + r * Sin(a) / .044f;
                    float y = -.0021f - .004f * gaze + (2 * v - 1) * r * Cos(a);
                    return Eye(x, Math.Clamp(y, Low(x), High(x)), lift);
                }, color, closed: false);
                Iris(.0093f, .0011f, 0x632f1b);
                Iris(.0065f, .0016f, 0x210f1b);
                if (open > .84f)
                {
                    _mesh.Material = FilmMaterial.Luminous;
                    _mesh.Oval(Eye(center - .049f * s, .0006f - .004f * gaze, .0022f), new(.0019f), 0xffeace, 0, 5, 7);
                }
            }
            _mesh.Material = FilmMaterial.Hair;
            _mesh.Sweep(v => Eye(v, High(v), .0021f), v => new(.0011f + .0012f * Sin(PI * v)), 0x32141c, 17, 6);
            _mesh.Sweep(v => Eye(v, .026f + .0043f * Sin(v * PI) - .0052f * v + gaze * .0038f * (1 - v), .0016f),
                v => new(.0033f * (1 - .65f * v)), 0x55221d, 16, 6);
        }
        _mesh.Material = FilmMaterial.Hair;
        // Sweep from the hairline to the knot along the skull, leaving the face open.
        Vector3 Strand(float u, float v, float relief)
        {
            float front = Smooth(-.08f, -.89f, Cos(u));
            float stop = 2.57f - 1.49f * front + .043f * Sin(7 * u);
            float a = float.Lerp(stop, .04f, v);
            float angle = u + .39f * v + .1f * Sin(u * 4) * v;
            float r = Sin(a) * (.108f + relief);
            return P(r * Sin(angle), (.139f + relief) * Cos(a), .013f + 1.14f * r * Cos(angle));
        }
        _mesh.Patch(32, 64, (u, v) => Strand(u, v, .003f * Sin(17 * u)), 0x43201b,
            (u, v) => .97f + .12f * Sin(12 * u) + .13f * Cos(31 * u));
        for (int i = 0; i < 63; i++)
        {
            float u = i * Tau / 63 + .048f * Sin(13.5f * i);
            _mesh.Sweep(v => Strand(u + .048f * Sin(4 * v + i * .91f), v, .0049f),
                v => new(.0021f + .0026f * Sin(PI * v)), i % 4 == 0 ? 0x6e3423u : 0x391819u, 24, 7);
        }
        Ball(new(0, .127f, .072f), new(.079f, .071f, .076f), 0x4e221e);
        for (int i = 0; i < 24; i++)
        {
            float u = i * Tau / 24;
            _mesh.Sweep(v =>
            {
                float a = .21f + 2.73f * v;
                float r = .076f * Sin(a);
                return P(r * Sin(u + 1.54f * v), .128f + .071f * Cos(a), .072f + r * Cos(u + 1.54f * v));
            }, v => new(.004f + .008f * Sin(PI * v)), i % 5 == 0 ? 0x793f2du : 0x48211cu, 18, 7);
        }
        for (int i = 0; i < 6; i++)
        {
            float side = i < 3 ? -1 : 1;
            var a = P(side * .093f, .022f, -.026f);
            var b = P(side * .128f, -.071f, .052f);
            var c = P(side * .09f, -.135f, .108f);
            var end = P(side * .071f, -.217f + .016f * i, .12f) +
                X * (_weather.Wind * (-.107f + .056f * Sin(3 * time + .51f * i)));
            _mesh.Sweep(v => Bezier(a, b, c, end, v), v => new(.0071f * (1 - .94f * v)),
                0x713625, 20, 6);
        }
        _mesh.Material = FilmMaterial.Metal;
        Cord(P(-.12f, .084f, .149f), P(.099f, .138f, .068f), .0034f, Brass);
        _mesh.Oval(P(-.123f, .084f, .149f), new(.011f), Seam, 0, 8, 10);
    }

    private readonly Vector3[] _tail = new Vector3[Walker.TailSegments + 1];

    private void Scarf(Vector3 neck, float t)
    {
        _mesh.Material = FilmMaterial.Fabric;
        _mesh.Patch(22, 53, (u, v) =>
        {
            float r = .121f + .018f * Sin(v * PI) + .0048f * Sin(19 * v + 1.43f * Cos(u));
            return neck + new Vector3(Sin(u) * r, .005f + .056f * v + .008f * Cos(2 * u), .92f * Cos(u) * r);
        }, _scarf, (u, v) => 1.1f + .089f * Sin(17 * v + Sin(u)));
        _mesh.Oval(neck + new Vector3(-.037f, .036f, .126f), new(.055f, .038f, .042f), _scarf, -.36f);
        for (int i = 0; i < 2; i++)
        {
            _walker.Tail(i, t, _tail);
            // Tie the first few centimetres over the collar, then follow the simulated strand.
            Vector3 Fabric(float u, float v)
            {
                float sample = v * Walker.TailSegments;
                int k = Math.Min(Walker.TailSegments - 1, (int)sample);
                var center = Vector3.Lerp(_tail[k], _tail[k + 1], sample - k);
                var a = _tail[k + 1] - _tail[Math.Max(0, k - 1)];
                var b = _tail[Math.Min(Walker.TailSegments, k + 2)] - _tail[k];
                var tangent = Vector3.Normalize(Vector3.Lerp(a, b, sample - k));
                var across = Vector3.Normalize(new Vector3(-tangent.Y, tangent.X, 0));
                var normal = Vector3.Cross(tangent, across);
                float width = (.059f + .066f * Smooth(0, .42f, v)) * (u - .5f) * (i == 0 ? 1 : .75f);
                float wave = 3.6f * t - 6.3f * v + i;
                float fold = .008f * Sin(Tau * 2.18f * u + .72f * Sin(wave)) +
                    .032f * Sin(wave) * (u - .5f) * v;
                return neck + new Vector3(-.031f - .019f * i, .034f, .129f + .135f * Smooth(0, .216f, v))
                    + center + across * width + normal * fold;
            }
            _mesh.Patch(48, 31, Fabric, _scarf, (u, v) => 1.04f + .16f * Sin(u * Tau * 2.36f), closed: false);
            foreach (float end in new[] { .914f, .946f })
                _mesh.Patch(2, 32, (u, v) => Fabric(u, end + .009f * v) + Z * .0015f, Seam, closed: false);
            for (int j = 0; j < 12; j++)
            {
                float u = j / 11f;
                var p = Fabric(u, 1);
                var d = (p - Fabric(u, .94f)) * .67f;
                _mesh.Sweep(v => p + d * v + X * (.007f * v * Sin(j + 3 * t + 4 * v)),
                    v => new(.002f * (1 - .57f * v)), _scarf, 5, 5);
            }
        }
    }
}
