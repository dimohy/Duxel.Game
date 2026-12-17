using System.Numerics;
using Duxel.Game;
using static Duxel.Game.FilmMeshBuilder;
using static System.MathF;

internal sealed partial class Pass
{
    private const uint Rust = 0xca5223, Copper = 0xf27627, Sock = 0x372020, Ivory = 0xffe1b4;
    private const float FoxStride = .587f;

    // A slightly winding track separates the silhouettes of the fore and hind paws in the long lens.
    private static Vector3 Trail(float d) => PathAt(d, .531f + .122f * Sin(2.21f * d - .94f) +
        .046f * Sin(.91f * d - 1.32f));
    private static Vector3 Ahead(float d) => Vector3.Normalize(Trail(d + .049f) - Trail(d - .049f));

    partial void Fox(float seconds, float travel)
    {
        float distance = travel + .24f + .152f * Sin(travel * 1.21f);
        float phase = distance * Tau / FoxStride;
        float step = Sin(phase);
        var forward = Ahead(distance);
        var side = Vector3.Normalize(Vector3.Cross(forward, Y));
        float turn = Smooth(1.1f, 2.67f, seconds) * Smooth(6.25f, 4.28f, seconds);
        turn += Smooth(7.92f, 9.08f, seconds) * .62f;
        var origin = Trail(distance);
        var rump = origin + .016f * step * side + (.322f - .016f * Cos(phase * 2 - .48f)) * Y - .166f * forward;
        var chest = origin - .014f * step * side + (.343f - .013f * Cos(phase * 2 - 1.71f)) * Y + .174f * forward;
        _mesh.Material = FilmMaterial.Fur;
        _mesh.Sweep(v => Vector3.Lerp(rump, chest, v) - .009f * Sin(v * PI) * Y,
            v => new(.109f - .016f * Sin(v * PI), .119f + .008f * v - .016f * Sin(v * PI)),
            Rust, 32, 43, .027f, 13);
        _mesh.Oval(rump, new(.107f, .12f, .114f), Rust);
        _mesh.Oval(chest, new(.11f, .128f, .115f), Copper);
        _mesh.Oval(chest + .066f * forward, new(.095f, .121f, .077f), Ivory);
        for (int s = -1; s <= 1; s += 2)
        {
            Paw(s, distance, true, rump, forward, side, step);
            Paw(s, distance, false, chest, forward, side, step);
        }
        var head = chest + (.116f - .063f * turn) * forward - .077f * turn * side +
            Y * (.117f + .057f * turn + .009f * Sin(phase * 2 - 1.8f));
        _mesh.Sweep(v => Vector3.Lerp(chest, head, v), v => new(.113f - .044f * v),
            Rust, 21, 33, .039f, 11);
        Ruff(chest, head, side);
        Face(head, seconds, turn, Atan2(-forward.X, -forward.Z));
        Tail(rump, seconds, phase, forward);
    }

    private void Ruff(Vector3 chest, Vector3 head, Vector3 side)
    {
        for (int i = 0; i < 123; i++)
        {
            float a = (i + .51f) * 2.39996f;
            var n = side * Sin(a) + Vector3.Normalize(Vector3.Cross(side, head - chest)) * Cos(a);
            float t = .39f + .26f * D(i, 15);
            var p = Vector3.Lerp(chest, head, t) + n * (.088f + .009f * D(i, 39));
            var end = p + Vector3.Normalize(chest - head) * .082f + n * (.027f + .013f * D(i, 14));
            _mesh.Patch(5, 2, (u, v) => Vector3.Lerp(p, end, v) + .011f * Sin(v * PI) * n +
                    .015f * (u - .5f) * (1 - v) * Vector3.Cross(n, Y),
                n.Y < -.32f ? Ivory : i % 3 == 0 ? 0xec762au : 0xd45922u, closed: false);
        }
    }

    private static Vector3 Footprint(float distance, int side, bool back)
    {
        var ahead = Ahead(distance);
        return Trail(distance) + (back ? -.167f : .176f) * ahead +
            Vector3.Cross(ahead, Y) * (side * (back ? .059f : .047f));
    }

    private void Paw(int side, float distance, bool back, Vector3 body, Vector3 forward, Vector3 across, float step)
    {
        const float stance = .584f;
        float offset = (side > 0 ? .5f : 0) + (back ? .661f : 0);
        float cycle = distance / FoxStride + offset;
        float phase = cycle - Floor(cycle);
        float mark = (Floor(cycle) - offset + .5f * stance) * FoxStride;
        float swing = Sat((phase - stance) / (1 - stance));
        float lift = Sq(Sin(PI * swing));
        var start = Footprint(mark, side, back);
        var finish = Footprint(mark + FoxStride, side, back);
        var toe = Vector3.Lerp(start, finish, Smooth(0, 1, swing)) +
            Y * (lift * (back ? .087f : .076f) * (1.24f - .48f * swing));
        _contacts.Add((toe, .065f));
        var planted = Vector3.Normalize(Vector3.Lerp(Ahead(mark), Ahead(mark + FoxStride), Smooth(0, 1, swing)));
        var foot = toe + Y * (.026f + .022f * lift) - .021f * planted;
        var joint = body + across * (.061f * side) + (.022f * side * step * (back ? 1 : -1)) * forward;
        var hock = foot + Y * (back ? .093f : .061f) - forward * (back ? .053f : .016f);
        var knee = Knee(joint, hock, back ? forward : -forward, back ? .142f : .155f);
        _mesh.Sweep(v => Vector3.Lerp(joint, knee, v), v => new(float.Lerp(back ? .065f : .049f, .035f, v),
            float.Lerp(back ? .09f : .061f, .037f, v)), Rust, 13, 17, .043f, 6);
        _mesh.Oval(knee, new(.037f, .04f, .038f), Rust, 0, 9, 15);
        _mesh.Sweep(v => Vector3.Lerp(knee, hock, v), v => new(.036f - .016f * v), 0xb34c21, 13, 14);
        _mesh.Sweep(v => Bezier(Vector3.Lerp(knee, hock, .6f), hock + .018f * forward, hock - .023f * forward, foot, v),
            v => new(.022f - .004f * Sin(v * PI)), Sock, 17, 14);
        _mesh.Sweep(v => foot + v * (.068f * planted - .029f * lift * Y), v => new(
            .018f + .013f * Sin(v * PI), .012f + .014f * Sin(v * PI)), Sock, 15, 16);
    }

    private void Tail(Vector3 rump, float t, float phase, Vector3 forward)
    {
        float sway = .112f * Sin(2.32f * t) + .041f * Sin(phase - 1.56f);
        var a = rump + Y * .041f - forward * .062f;
        var b = a - forward * .192f + new Vector3(.013f + .034f * Sin(phase), .031f, 0);
        var c = a + new Vector3(.16f + sway, -.291f + .043f * Sin(2.12f * t), .361f);
        var d = a + new Vector3(.295f + sway, -.174f + .058f * Sin(2.32f * t - 1.4f), .494f);
        Vector3 Spine(float v) => Bezier(a, b, c, d, v);
        float Size(float v) => .036f * (1 - v) + .068f * Pow(Max(.001f, Sin(v * PI)), .68f);
        // Keep the color transition continuous across the sweep and break the outline with tapered tufts.
        _mesh.Sweep(v => Spine(.784f * v), v => new(Size(.784f * v)), Rust, 30, 33, .053f, 12);
        _mesh.Sweep(v => Spine(.766f + .234f * v), v => new(Size(.766f + .234f * v)), Ivory, 13, 32, .068f, 11);
        for (int i = 0; i < 356; i++)
        {
            float v = .033f + .85f * (.5f + .5f * D(i, 77));
            float u = 2.39996f * i;
            var dir = Vector3.Normalize(Spine(v + .015f) - Spine(v));
            var radial = Vector3.Normalize(Vector3.Cross(dir, Y));
            var n = Cos(u) * radial + Sin(u) * Vector3.Cross(radial, dir);
            float length = Min(1 - v, .21f + .069f * D(i, 33));
            _mesh.Patch(5, 2, (u, f) => Spine(v + f * length) +
                n * (Size(v + f * length) * (.92f + .23f * f) + .009f * f) +
                Vector3.Cross(dir, n) * (.017f * (u - .5f) * (1 - f)),
                v > .71f ? Ivory : i % 3 == 0 ? Copper : Rust, closed: false);
        }
    }

    private void Face(Vector3 head, float t, float turn, float yaw)
    {
        float look = float.Lerp(yaw + .32f, 2.06f, turn) + .087f * Sin(t * 2.6f);
        var rotation = Matrix4x4.CreateRotationX(.34f * turn - .16f) * Matrix4x4.CreateRotationY(look);
        Vector3 P(float x, float y, float z) => head + Vector3.TransformNormal(new(x, y, z), rotation);
        void Oval(Vector3 p, Vector3 r, uint color) => _mesh.Patch(14, 21, (u, v) =>
        {
            float f = (v - .5f) * (PI - .002f);
            var q = p + r * new Vector3(Cos(f) * Sin(u), Sin(f), Cos(f) * Cos(u));
            return P(q.X, q.Y, q.Z);
        }, color);
        Oval(default, new(.093f, .088f, .104f), Copper);
        Oval(new(0, -.037f, -.061f), new(.084f, .055f, .073f), Ivory);
        _mesh.Sweep(v => P(0, -.019f - .014f * v, -.05f - .13f * v),
            v => new(.068f - .046f * v, .049f - .03f * v), Copper, 15, 19);
        _mesh.Material = FilmMaterial.Lacquer;
        Oval(new(0, -.033f, -.179f), new(.022f, .016f, .016f), 0x1c1420);
        _mesh.Material = FilmMaterial.Fur;
        for (int s = -1; s <= 1; s += 2)
        {
            float twitch = Sin(5.3f * t + s) * .017f * Smooth(.67f, .95f, Sin(2.7f * t));
            Vector3 Ear(float u, float v) => P(s * (.049f + .044f * v) + .044f * Sin(u) * (1 - .96f * v),
                .041f + .125f * v, .006f + .036f * v + .027f * Cos(u) * (1 - v) + twitch * v);
            _mesh.Patch(16, 19, Ear, 0x432324);
            _mesh.Patch(10, 12, (u, v) => Ear(PI + (u - .5f) * 2.32f, .05f + v * .73f) -
                Vector3.TransformNormal(Z, rotation) * .004f, 0xc17759, closed: false);
            for (int i = 0; i < 7; i++)
            {
                float y = -.023f - .005f * i;
                _mesh.Sweep(v => P(s * (.065f + .046f * v), y - .022f * v, -.032f + v * (.034f + .012f * i)),
                    v => new(.021f * (1.01f - v)), Ivory, 7, 7);
            }
            Oval(new(.051f * s, .01f, -.079f), new(.017f, .011f, .014f), Sock);
            Oval(new(.057f * s, .01f, -.087f), new(.009f, .008f, .009f), 0x16141b);
            _mesh.Material = FilmMaterial.Luminous;
            _mesh.Oval(P(.062f * s, .015f, -.093f), new(.0032f), 0xffd880, 0, 6, 7);
            _mesh.Material = FilmMaterial.Fur;
        }
    }
}
