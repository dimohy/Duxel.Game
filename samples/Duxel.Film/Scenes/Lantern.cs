using System.Numerics;
using Duxel.Game;
using static System.MathF;
using static Duxel.Game.FilmMeshBuilder;

internal sealed partial class Pass
{
    private Vector3 Hand(float time, bool holds)
    {
        var (wrist, palm) = _walker.Hand(holds);
        _mesh.Material = FilmMaterial.Skin;
        _mesh.Oval(Vector3.Lerp(wrist, palm, .48f), new(.031f, .032f, .029f), 0xcf895d, 0, 10, 14);
        _mesh.Oval(palm, new(.034f, .052f, .039f), 0xe09a6c, holds ? -.63f : -.21f);
        var bar = _walker.Grip;
        for (int i = 0; i < 4; i++)
        {
            float z = (i - 1.5f) * .016f;
            var a = palm + new Vector3(.009f, -.011f, z);
            var b = holds ? bar + new Vector3(.017f, .047f, z) : a + new Vector3(-.023f, -.041f, 0);
            var c = holds ? bar + new Vector3(.026f, -.022f, z) : a + new Vector3(0, -.066f, 0);
            var d = holds ? bar + new Vector3(-.013f, -.017f, z) : a + new Vector3(.027f, -.073f + .008f * i, 0);
            _mesh.Sweep(v => Bezier(a, b, c, d, v), v => new(.0095f - .0024f * v), 0xf1ae78, 10, 7);
        }
        _mesh.Sweep(v => palm + new Vector3(.033f * v, .02f - .012f * v * v, .018f + .011f * v),
            v => new(.014f - v * .005f), 0xd48a63, 7, 8);
        return holds ? Lantern(bar, time) : default;
    }

    private Vector3 Lantern(Vector3 bar, float time)
    {
        var p = _walker.Light(time);
        _mesh.Material = FilmMaterial.Metal;
        for (int sign = -1; sign <= 1; sign += 2)
        {
            var a = bar + sign * .039f * X;
            var b = p + sign * .081f * X + .1f * Y;
            _mesh.Sweep(v => Bezier(a, a + sign * .055f * X, b + .061f * Y, b, v), _ => new(.0052f),
                Bronze, 16, 9);
            _mesh.Oval(b, new(.012f), Brass, 0, 6, 10);
        }
        Cord(bar - .05f * X, bar + .05f * X, .012f, Bronze);
        _mesh.Patch(15, 42, (u, v) => p + Y * (.085f + .052f * v) +
            new Vector3(Sin(u), 0, Cos(u)) * (.027f + .06f * Sq(1 - v)), Brass);
        _mesh.Sweep(v => p + Y * (.131f + .027f * v), _ => new(.026f), Bronze, 6, 24, .077f, 8);
        _mesh.Oval(p + .158f * Y, new(.035f, .009f, .035f), Brass, 0, 7, 20);
        _mesh.Oval(p - .089f * Y, new(.08f, .037f, .08f), Bronze, 0, 14, 30);
        foreach (float y in new[] { -.11f, -.088f, -.079f, .078f, .088f })
            Loop(p + y * Y, y == -.11f ? .066f : .079f, .0065f, y == -.079f ? Brass : Bronze);
        for (int i = 0; i < 6; i++)
        {
            float theta = i * Tau / 6 + .33f;
            var edge = X * Sin(theta) + Z * Cos(theta);
            _mesh.Sweep(v => p + edge * (.072f + .011f * Sin(v * PI)) + Y * (.166f * v - .083f),
                _ => new(.005f), Brass, 16, 8);
        }
        float glow = Sat(_weather.Lantern);
        _mesh.Material = _weather.Lantern > 0 ? FilmMaterial.Luminous : FilmMaterial.Lacquer;
        uint glass = Rgb(Ink(Mix(0x273a44, 0xffce57, glow)));
        _mesh.Patch(23, 48, (u, v) => p + Y * (.168f * v - .084f) +
            new Vector3(Sin(u), 0, Cos(u)) * (.052f + .015f * Sin(v * PI)), glass,
            (u, v) => .67f + .42f * Sin(v * PI) + .31f * Cos(4 * u) * Sin(PI * v));
        if (_weather.Lantern > 0)
            _mesh.Oval(p + Z * .064f, new(.026f, .048f + .008f * Sin(time * 5), .006f),
                Rgb(Ink(Mix(0x394348, 0xfffdda, glow))));
        return p;
    }
}
