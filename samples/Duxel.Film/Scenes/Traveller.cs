using System.Numerics;
using Duxel.Game;
using static System.MathF;
using static Duxel.Game.FilmMeshBuilder;

internal sealed partial class Pass
{
    private readonly FilmCapsule[] _legs = new FilmCapsule[4];

    private Vector3 Hiker(float time)
    {
        float phase = _walker.Phase;
        float turn = Smooth(3.26f, 4.74f, time) * Smooth(7.42f, 5.89f, time);
        var waist = _walker.Waist;
        var chest = _walker.Chest;
        var neck = _walker.Neck - Y * .03f;
        _walker.Dress(_mesh);
        Coat(time, phase, waist, Leg(false), Leg(true));
        var lamp = Hand(time, true);
        Hand(time, false);
        Satchel(waist, chest, phase);
        Mantle(neck, phase);
        Head(neck, time, phase, turn);
        Scarf(neck, time);
        return lamp;
    }

    private Vector3 Leg(bool right)
    {
        var (knee, ankle, ball, heel) = _walker.Leg(right);
        int side = right ? 2 : 0;
        _legs[side] = new(_walker.Thigh(right), knee, .103f);
        _legs[side + 1] = new(knee, ankle, .094f);
        _contacts.Add((heel, .082f));
        _contacts.Add((ball - Y * .022f, .079f));
        return Vector3.Lerp(knee, ankle, .18f);
    }

    private void Coat(float time, float phase, Vector3 waist, Vector3 left, Vector3 right)
    {
        _mesh.Material = FilmMaterial.Fabric;
        var hips = _walker.Pelvis;
        var under = (left + right) * .5f - waist;
        float step = (right.Z - left.Z) * .5f;
        float wind = _weather.Wind;
        float Pleats(float u, float v) => .65f * Sin(u * 11 + .81f * v + .39f * Sin(phase - 2 * v)) +
            .34f * Sin(u * 19 + 2 * v) + .18f * Sin(32 * u - v * 5) + .71f * Cos(u * 6 - 2.4f * v);
        Vector3 Skirt(float u, float v)
        {
            float s = Sin(u), c = Cos(u);
            float gust = wind * (.071f + .045f * Sin(3.07f * time - v * 4 + c));
            float ripple = .011f * (.36f + 2.27f * v) * Pleats(u, v);
            float hip = .050f * Smooth(0, .24f, v);
            float width = .145f + hip + .119f * v * v + ripple;
            float depth = .106f + hip + .155f * v * v + ripple;
            float hem = .014f * Sin(u * 5 + 3 * v - phase) + .016f * Sin(u * 2 + phase * 2) + .019f * s;
            float floatOut = Smooth(.18f, 1, v);
            float rise = Max(left.Y, right.Y) - .368f;
            var loose = waist + new Vector3(
                s * width - gust * v * v + floatOut * (.49f * under.X + .028f * Sin(phase - v * 2.32f)),
                -.665f * v + hem * v * v + .037f * v * Abs(s) + .16f * rise * floatOut +
                    hips.Y * s * width * (1 - floatOut),
                c * depth + .096f * v * v + .86f * under.Z * floatOut +
                    s * (float.Lerp(hips.Z * width, step * .46f, floatOut) + .017f * v * Sin(phase - 1.74f)));
            var fit = FilmCapsule.Drape(loose, new(s, c), _legs, .048f);
            return fit + new Vector3(s, 0, c) * (.21f * ripple * Smooth(0, .03f, Vector3.Distance(loose, fit)));
        }
        _mesh.Patch(53, 116, Skirt, _coat, (u, v) =>
            1.03f + .104f * Pleats(u, v) - .19f * v + .046f * Sin(27 * u + .68f * Sin(9 * v)));
        Vector3 Over(float u, float v, float outward) =>
            Skirt(u, v) + new Vector3(Sin(u) * outward, 0, Cos(u) * outward);
        foreach (float at in new[] { .936f, .951f, .994f })
        {
            _mesh.Patch(2, 124, (u, v) => Over(u, at + (v - .5f) * (at > .95f ? .009f : .0037f), .0019f),
                at < .98f ? Seam : 0x112a36u);
        }
        _mesh.Patch(4, 116, (u, v) =>
        {
            var lining = Skirt(u, 1) + new Vector3(-.027f * Sin(u) * v,
                -.028f * v + .012f * v * Sin(u * 22), -.022f * Cos(u) * v);
            return FilmCapsule.Drape(lining, new(Sin(u), Cos(u)), _legs, .019f * v);
        }, Cream);
        for (int i = 0; i < 34; i++)
        {
            float angle = Tau * i / 34;
            _mesh.Patch(2, 3, (u, v) => Over(angle + (u - .5f) * .032f * Sin(PI * v), .895f + v * .035f, .0031f),
                Seam, closed: false);
        }

        _mesh.Material = FilmMaterial.Leather;
        var back = Vector3.Normalize(Vector3.Cross(hips, Y));
        Vector3 Belt(float angle, float y, float width) => waist + hips * (.165f + width) * Sin(angle) +
            Y * y + back * (.129f + width) * Cos(angle);
        _mesh.Patch(9, 55, (u, v) => Belt(u, (v - .5f) * .066f, 0), 0x743d26);
        foreach (int sign in new[] { -1, 1 })
            _mesh.Sweep(v => Belt(Tau * v, sign * .026f, .001f),
                _ => new(.0027f), Brass, 46, 6);
    }
}
