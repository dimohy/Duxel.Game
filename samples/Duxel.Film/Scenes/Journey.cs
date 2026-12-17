using System.Numerics;
using Duxel.Core;
using Duxel.Game;
using static System.MathF;
using static Duxel.Game.FilmMeshBuilder;

internal sealed partial class Pass
{
    private const float EyeHeight = 2.053f, Horizon = 1089, Lens = 8250, CameraZ = 27.2f;
    private readonly Walker _walker;
    private readonly FilmMeshBuilder _mesh = new();
    private readonly FilmPainter _painter = new();
    private readonly List<(Vector3 Point, float Size)> _contacts = [];
    private const uint Brass = 0xc98a3f, Bronze = 0x66402a, Seam = 0xe6ab55, Cream = 0xe5ca9f;
    private static readonly Vector3 X = Vector3.UnitX, Y = Vector3.UnitY, Z = Vector3.UnitZ;

    private Camera3D Camera(float top, float bottom, float left = 0, float right = W)
    {
        var eye = new Vector3(0, EyeHeight, CameraZ);
        int x = (int)(left * _scale), y = (int)(top * _scale);
        int w = (int)(right * _scale) - x, h = (int)(bottom * _scale) - y;
        float f = Lens * _scale;
        var projection = Matrix4x4.CreatePerspectiveOffCenter((x - W * .5f * _scale) / f, (x + w - W * .5f * _scale) / f,
            (Horizon * _scale - y - h) / f, (Horizon * _scale - y) / f, 1, 158);
        return new(new(x, y, w, h), eye, eye - Z, Y, projection);
    }

    private static Vector2 Project(Vector3 world)
    {
        float s = Lens / (CameraZ - world.Z);
        return new(W * .5f + s * world.X, Horizon + s * (EyeHeight - world.Y));
    }

    private static Vector3 PathAt(float distance, float side)
    {
        float s = Lens / (CameraZ + distance);
        float x = (Center(Horizon + s * EyeHeight) - W * .5f) / s;
        return new(x + side, 0, -distance);
    }

    private static Vector3 Knee(Vector3 hip, Vector3 ankle, Vector3 forward, float length)
    {
        var axis = ankle - hip;
        var direction = Vector3.Normalize(axis);
        var perpendicular = Vector3.Normalize(forward - Vector3.Dot(forward, direction) * direction);
        float offset = Sqrt(Max(.00005f, length * length - .25f * axis.LengthSquared()));
        return (hip + ankle) * .5f + perpendicular * offset;
    }

    partial void Journey(float seconds)
    {
        float travel = _walker.Sample(seconds);
        var center = _walker.Hip with { Y = 0 };
        float scale = Lens / (CameraZ + travel);
        _mesh.Clear();
        _contacts.Clear();
        var lamp = Hiker(seconds);
        if (_weather.Fox && !_weather.StudyAngle.HasValue) Fox(seconds, travel);
        var mesh = _mesh.Build();
        float flame = _weather.Lantern * (.99f + .046f * Sin(5.17f * seconds) + .024f * Sin(9.3f * seconds + .73f));
        var key = new Lighting3D(new(.19f, .345f, -.86f), new(1, .881f, .74f), .63f, .94f)
        {
            PointLight = new(lamp, 1.13f, new(1, .53f, .19f), 1.91f * flame)
        };
        key = key with { ShadowMap = key.SunShadows(center + new Vector3(.18f, .87f, .04f), 2.83f, .83f, 1024) };
        if (_weather.StudyAngle is float angle)
        {
            Study(seconds, angle, mesh, key, lamp, flame);
            return;
        }
        var pool = Project(lamp with { Y = 0 });
        _g.Glow(pool, new(1.27f * scale, .44f * scale), C(0xf99734, .59f * Sat(flame)));
        _g.Glow(pool, new(.69f * scale, .24f * scale), C(0xffcb62, .36f * Sat(flame)));
        _painter.GroundShadow(_g, mesh, Camera(1300, 1915), key, C(0x0d0f1c, .45f),
            softness: (int)Max(1, 12 * _scale), joints: _walker.Joints);
        foreach (var (point, size) in _contacts) Contact(point, size);
        _painter.Draw(_g, mesh, Camera(1010, 1824, 36, 993), key, seconds, joints: _walker.Joints);
        var spot = Project(lamp);
        _g.Glow(spot, new(.55f * scale), C(0xff7e1e, Sat(.41f * flame)));
        _g.Glow(spot, new(.26f * scale), C(0xffb22b, Sat(.42f * flame)));
        _g.Glow(spot, new(.076f * scale, .12f * scale), C(0xfff2a4, Sat(.91f * flame)));
        Motes(seconds, lamp, scale, flame);
        if (_weather.ShowSkeleton) _walker.DrawSkeleton(_g.Target, Camera(1010, 1824, 36, 993));
    }

    private void Contact(Vector3 p, float size)
    {
        var basePoint = Project(p with { Y = 0 });
        float s = Lens / (CameraZ - p.Z) * size;
        float weight = Exp(-Max(0, p.Y) * 13);
        _g.Glow(basePoint, new(2.1f * s, .79f * s), C(0x0e0a15, .91f * weight));
        _g.Glow(basePoint, new(1.26f * s, .4f * s), C(0x0a0710, weight));
    }

    private void Motes(float time, Vector3 lamp, float scale, float flame)
    {
        for (int i = 0; i < 50; i++)
        {
            float age = time * (.12f + .042f * D(i, 13)) + i * .618f;
            age -= Floor(age);
            float glow = Sat(flame * .66f * Sin(PI * age) * (.72f + .36f * Sin(i + 4 * time)));
            var p = Project(lamp) + scale * new Vector2(.83f * D(i, 33) - age * _weather.Wind * .43f +
                .06f * Sin(i + time * 1.7f), .58f - age * 1.49f);
            _g.Glow(p, new(6.1f), C(0xffa642, glow * .47f));
            _g.Ellipse(p, new(1.1f, 1.32f), C(0xffde88, glow));
        }
    }

    private void Cord(Vector3 a, Vector3 b, float r, uint color, int sides = 8) =>
        _mesh.Sweep(t => Vector3.Lerp(a, b, t), _ => new(r), color, 2, sides);

    private void Loop(Vector3 p, float radius, float size, uint color, bool vertical = false)
    {
        _mesh.Sweep(t => p + radius * (Sin(Tau * t) * X + Cos(Tau * t) * (vertical ? Y : Z)),
            _ => new(size), color, 36, 7);
    }
}
