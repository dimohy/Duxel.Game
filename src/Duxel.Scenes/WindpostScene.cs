using System.Numerics;
using Duxel.Core;
using Duxel.Game;
using static System.MathF;
using static System.Numerics.Matrix4x4;

namespace Duxel.Scenes;

public enum WindpostProp { Grove, Mill, Port, Balloon, Cloud, Ring }

/// <summary>Windpost's shared landscape and procedural models. Add actors to Batch between Begin and End.</summary>
public sealed class WindpostScene
{
    public const float RingRadius = 2.35f;
    public MeshBatch Batch { get; } = new();
    private bool _normals;
    private static readonly UiMeshGeometry Box = MeshBuilder.Cube(), Gem = MeshBuilder.Icosahedron(),
        Post = MeshBuilder.Cylinder(8), Cone = MeshBuilder.Cylinder(8, 0), Roof = MeshBuilder.Cylinder(4, 0),
        Tower = MeshBuilder.Cylinder(12, .7f), Hoop = MeshBuilder.Torus(56, 8, .054f),
        Inlay = MeshBuilder.Torus(56, 4, .014f), Land = IslandMesh();
    private static readonly Lighting3D Sunlight = new(new(-.54f, .96f, .47f), new(1, .945f, .80f),
        SceneEffects.Default.Ambient, SceneEffects.Default.SunIntensity, new(.62f, .83f, .93f), 12, .019f);
    private float _time;
    private Vector4 _tint;
    private Matrix4x4 _root;

    private static UiColor C(uint rgb) => new((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
    private Material3D Paint(uint color, bool bright = false) => new(Material3D.ToVector(C(color)) * _tint,
        Shader: _normals ? UiMeshShader.Normals : bright ? UiMeshShader.Unlit : UiMeshShader.Lit);

    private void Put(UiMeshGeometry mesh, uint color, Vector3 center, Vector3 dimensions,
        bool bright = false, float yaw = 0, float roll = 0, float pitch = 0)
    {
        var world = CreateScale(dimensions);
        if (yaw != 0 || roll != 0 || pitch != 0) world *= CreateFromYawPitchRoll(yaw, pitch, roll);
        world *= CreateTranslation(center);
        Batch.Draw(mesh, world * _root, Paint(color, bright));
    }

    public void Begin(UiImmediateContext ui, Camera3D camera, float seconds, bool shadows = true, bool normals = false,
        bool horizon = true)
        => Begin(ui, camera, seconds, Lighting(camera, seconds, shadows), normals, horizon);

    /// <summary>The sun camera follows the view. A moving warm light picks out nearby actors.</summary>
    public static Lighting3D Lighting(Camera3D camera, float seconds, bool shadows = true)
        => Lighting(camera, seconds, SceneEffects.Default, shadows);

    public static Lighting3D Lighting(Camera3D camera, float seconds, SceneEffects effects, bool shadows = true)
    {
        ArgumentNullException.ThrowIfNull(effects);
        effects.Validate();
        var area = camera.Viewport;
        var center = camera.Ray(new(area.X + area.Width / 2, area.Y + area.Height / 2)).At(17);
        var lamp = center + new Vector3(3.4f * Sin(seconds * .72f), 2, 3 * Cos(seconds * .72f));
        var sun = Sunlight with
        {
            ToLight = Vector3.TransformNormal(Sunlight.ToLight, CreateRotationY(effects.SunAngle * (PI / 180))),
            Ambient = effects.Ambient, Intensity = effects.SunIntensity
        };
        return sun with
        {
            ShadowMap = shadows && effects.Shadows && effects.ShadowStrength > 0 && sun.Intensity > 0
                ? sun.SunShadows(center, 48, effects.ShadowStrength, effects.ShadowResolution) : default,
            PointLight = new(lamp, 7, new(1, .56f, .19f), effects.PointIntensity),
            PostEffects = effects.PostProcessing ? effects.Post : default
        };
    }

    public void Begin(UiImmediateContext ui, Camera3D camera, float seconds, Lighting3D lighting, bool normals = false,
        bool horizon = true)
    {
        _time = seconds;
        _normals = normals;
        Sky(ui, camera);
        Batch.Begin(camera, normals ? Sunlight with { FogDensity = 0 } : lighting);
        _tint = Vector4.One;
        _root = Identity;
        if (horizon) Horizon();
    }

    public void Draw(WindpostProp prop, Matrix4x4 world, int seed = 0, UiColor? tint = null, bool current = false)
    {
        _root = world;
        _tint = tint is { } color ? Material3D.ToVector(color) : Vector4.One;
        switch (prop)
        {
            case WindpostProp.Grove or WindpostProp.Mill or WindpostProp.Port:
                if (Batch.Visible(new(-7, -9, -7), new(7, 9, 7), world)) Island(prop, seed);
                break;
            case WindpostProp.Balloon:
                if (Batch.Visible(new(-2, -4, -2), new(2, 3, 2), world)) Balloon(seed);
                break;
            case WindpostProp.Ring: Ring(current); break;
            case WindpostProp.Cloud: Cloud(Vector3.Zero, 1, seed); break;
            default: throw new ArgumentOutOfRangeException(nameof(prop));
        }
    }

    public void End(UiImmediateContext ui, string layer = "Windpost/World", int depthScope = 71) =>
        Batch.End(ui, layer, depthScope);

    private static void Sky(UiImmediateContext ui, Camera3D camera)
    {
        var r = camera.Viewport;
        var draw = ui.GetWindowDrawList();
        var top = C(0x308ad2);
        var haze = C(0xffedce);
        var middle = C(0xa1e3ef);
        var lower = C(0x4187b7);
        void Band(float a, float b, UiColor from, UiColor to) =>
            draw.AddRectFilledMultiColor(new(r.X, r.Y + r.Height * a, r.Width, r.Height * (b - a)), from, from, to, to);
        Band(0, .32f, top, middle);
        Band(.32f, .46f, middle, haze);
        Band(.46f, .68f, haze, middle);
        Band(.68f, 1, middle, lower);
        var sun = new UiVector2(r.X + r.Width * .255f, r.Y + r.Height * .165f);
        for (int i = 11; i >= 1; i--)
            draw.AddCircleFilled(sun, r.Height * (.058f + i * .008f), new(255, 248, 208, 16), ui.WhiteTextureId, 64);
        draw.AddCircleFilled(sun, r.Height * .058f, new(255, 253, 227), ui.WhiteTextureId, 64);
    }

    private static float Sample(int i, int seed)
    {
        uint v = unchecked((uint)(i * 0x2C1B3C6D + seed * 0x297A2D39));
        v ^= v >> 16;
        v *= 0x7feb352d;
        v ^= v >> 15;
        return (v & 65535) / 65535f;
    }

    private void Horizon()
    {
        for (int i = 0; i < 103; i++)
        {
            float x = Sample(i, 2) * 112 - 56;
            float y = Sample(i, 3) * 7 - 22;
            float z = 20 - Sample(i, 4) * 265;
            float size = 1.25f + Sample(i, 8) * 2.65f;
            if (i % 4 == 1)
            {
                x = (i % 8 == 1 ? -1 : 1) * (18 + Abs(x));
                y += 16;
                if (i % 12 == 1) y += 11;
            }
            var point = new Vector3(x + 1.8f * Sin(_time * .14f + i), y, z);
            if (Batch.Visible(point - new Vector3(size * 4), point + new Vector3(size * 4), Identity))
                Cloud(point, size, i);
        }
        for (int i = 0; i < 58; i++)
        {
            float x = (i % 2 == 0 ? -1 : 1) * (23 + 26 * Sample(i, 10));
            float z = 5 - Sample(i, 6) * 215;
            float y = 19 + Sample(i, 7) * 24;
            Put(Cone, i % 2 == 0 ? 0x3d80b4u : 0x46999bu, new(x, -30 + y * .5f, z), new(15 + i % 6, y, 18));
            Put(Cone, 0xf6f4e9, new(x, -30 + y * .91f, z), new((15 + i % 6) * .19f, y * .19f, 3.45f));
        }
    }

    private void Cloud(Vector3 at, float size, int seed)
    {
        for (int k = 0; k < 5; k++)
        {
            float h = 1.1f + Sample(k + 1, seed) * 1.8f - .35f * Abs(k - 2);
            var p = at + new Vector3((k - 2) * .94f, h * .22f, Sample(k, seed) * .9f) * size;
            Put(Gem, 0xdcf3ff, p, new Vector3(2.87f, h * .79f, 2.14f) * size, yaw: k * .51f);
        }
    }

    private void Balloon(int seed)
    {
        _root = CreateTranslation(0, Sin(_time * .83f + seed) * .52f, 0) * _root;
        for (int i = 0; i < 10; i++)
        {
            float a = i * Tau / 10;
            uint color = i % 2 == 0 ? 0xff6337u : 0xffdfacu;
            Put(Gem, color, new(Cos(a) * .62f, 0, Sin(a) * .62f), new(1.74f, 3.68f, 1.68f), yaw: -a);
        }
        Put(Tower, 0xe58034, new(0, -1.43f, 0), new(1.1f, .67f, 1.1f), roll: PI);
        Put(Post, 0x8f4330, new(0, -1.77f, 0), new(.94f, .15f, .94f));
        for (int i = 0; i < 4; i++)
            Put(Post, 0x594239, new(i % 2 == 0 ? .26f : -.26f, -2.13f, i < 2 ? .26f : -.26f), new(.035f, .8f, .035f));
        Put(Tower, 0xbd6739, new(0, -2.55f, 0), new(.71f, .53f, .71f), roll: PI);
        Put(Post, 0xffc55e, new(0, -2.32f, 0), new(.81f, .09f, .81f));
    }

    private void Ring(bool current)
    {
        const float radius = RingRadius;
        Put(Hoop, current ? 0xffa724u : 0x26d5bbu, default, new(radius));
        Put(Inlay, current ? 0xfff9adu : 0xc1fff0u, new(0, 0, .12f), new(radius), true);
        if (!current) return;
        for (int i = 0; i < 12; i++)
        {
            float a = _time * .87f + i * Tau / 12;
            float r = radius + .28f + .08f * Cos(a * 5);
            Put(Gem, 0xffeb7a, new(Cos(a) * r, Sin(a) * r, 0), new(.14f, .27f, .14f), true, roll: a);
        }
        Put(Box, 0xffbb36, new(0, radius + .5f, 0), new(.59f, .59f, .13f), roll: PI / 4);
        Put(Box, 0xfff7c4, new(0, radius + .5f, .1f), new(.43f, .29f, .06f), true);
    }

    private static UiMeshGeometry IslandMesh()
    {
        var m = new MeshBuilder();
        const int sides = 15;
        Vector3 Edge(int i, int tier)
        {
            int n = i % sides;
            float a = n * (Tau / sides);
            float r = 3.7f + .75f * Sample(n, 21);
            var (width, y) = tier switch
            {
                0 => (1f, 0f),
                1 => (1.045f, -.38f - .16f * Sample(n, 28)),
                2 => (.96f, -.85f - .21f * Sample(n, 29)),
                3 => (.84f - Sample(n, 30) * .13f, -2.1f - Sample(n, 31) * 1.3f),
                _ => (.25f + .12f * Sample(n, 32), -4.3f - Sample(n, 33))
            };
            return new(Cos(a) * r * width, y, Sin(a) * r * width);
        }
        uint[] grass = [0x87ce6a, 0x95cf6e, 0x84cc72, 0x98ca63];
        uint[] rock = [0x545b78, 0x496078, 0x646684, 0x726a82, 0x826c79, 0x5e637b];
        for (int i = 0; i < sides; i++)
        {
            m.Triangle(default, Edge(i + 1, 0), Edge(i, 0), C(grass[i % 4]));
            for (int k = 0; k < 4; k++)
            {
                var a = Edge(i, k);
                var b = Edge(i + 1, k);
                var c = Edge(i + 1, k + 1);
                var d = Edge(i, k + 1);
                var first = k == 0 ? 0x71b564u : k == 1 ? 0xcb8955u : rock[(i * 5 + k) % 6];
                var second = k == 0 ? 0x68a95bu : k == 1 ? 0x9c6754u : rock[(i + 2 * k) % 6];
                m.Triangle(a, b, c, C(first));
                m.Triangle(a, c, d, C(second));
            }
            m.Triangle(new(0, -6.4f, 0), Edge(i, 4), Edge(i + 1, 4), C(rock[i % 6]));
        }
        return m.Build();
    }

    private void Island(WindpostProp kind, int seed)
    {
        Batch.Draw(Land, _root, Paint(0xffffff));
        for (int i = 0; i < 9; i++)
        {
            float a = (i + .15f * seed) * (Tau / 9);
            float distance = 2.9f + .48f * Sample(seed, i);
            float x = Cos(a) * distance, z = Sin(a) * distance;
            if (z > 1.2f && kind != WindpostProp.Grove && Abs(x) < 2.4f) continue;
            float scale = .62f + Sample(i + 7, seed) * .76f;
            if (i % 3 == 2) Maple(x, z, scale); else Pine(x, z, scale);
        }
        if (kind != WindpostProp.Grove)
        {
            for (int i = 0; i < 7; i++)
                Put(Post, 0xeec681, new(.52f * Sin(i * .57f), .012f, .8f + .45f * i), new(1.2f, .02f, .91f));
            if (kind == WindpostProp.Port) PostOffice(seed); else Mill();
            for (int i = 0; i < 3; i++)
            {
                var p = new Vector3(-1.67f + .53f * i, .26f, 2.9f);
                Put(Box, 0xffedc4, p, new(.105f, .54f, .105f));
            }
            Put(Box, 0xffdfb2, new(-1.14f, .33f, 2.9f), new(1.43f, .11f, .08f));
        }
        else
        {
            Pine(.5f, .5f, 2.1f);
            Maple(-1.1f, .74f, 1.24f);
            Pine(-.4f, -1.6f, 1.5f);
        }
        for (int i = 0; i < 12; i++)
        {
            float a = i * 2.37f;
            float r = 2.15f + .72f * Sample(seed, i);
            Put(Gem, i % 2 == 0 ? 0xfff3b7u : 0xf67048u, new(Cos(a) * r, .12f, Sin(a) * r), new(.27f, .26f, .27f));
        }
        for (int i = 0; i < 6; i++)
        {
            float a = i * 2.4f;
            var p = new Vector3(3.3f * Cos(a), -3.8f - Sample(i, seed) * 2, 3.3f * Sin(a));
            Put(Gem, 0x676e92, p, new(.7f, 1.3f, .68f), roll: i);
        }
    }

    private void Pine(float x, float z, float s)
    {
        Put(Post, 0x804132, new(x, .39f * s, z), new(.2f * s, .78f * s, .2f * s));
        Put(Cone, 0x18796b, new(x, 1.05f * s, z), new Vector3(1.35f, 1.55f, 1.35f) * s);
        Put(Cone, 0x29ac75, new(x, 1.58f * s, z), new Vector3(1.1f, 1.42f, 1.1f) * s);
        Put(Cone, 0x70c862, new(x, 2 * s, z), new Vector3(.74f, 1.04f, .74f) * s);
    }

    private void Maple(float x, float z, float s)
    {
        Put(Post, 0x7b473b, new(x, .54f * s, z), new Vector3(.23f, 1.05f, .23f) * s);
        Put(Gem, 0xff9e35, new(x, 1.28f * s, z), new Vector3(1.72f, 1.91f, 1.6f) * s);
        Put(Gem, 0xffce49, new(x + .35f * s, 1.6f * s, z + .16f), new Vector3(1.24f, 1.34f, 1.08f) * s);
    }

    private void PostOffice(int seed)
    {
        Put(Box, 0xffedbd, new(0, 1, 0), new(2.66f, 2, 2.15f));
        Put(Box, 0xad5130, new(0, .17f, 0), new(2.73f, .34f, 2.22f));
        Put(Roof, 0xf44829, new(0, 2.68f, 0), new(4.5f, 1.62f, 4.25f), yaw: PI / 4);
        Put(Box, 0xbf4933, new(.86f, 2.88f, -.53f), new(.51f, 1.43f, .5f));
        Put(Box, 0xffe3a3, new(.86f, 3.58f, -.53f), new(.66f, .16f, .67f));
        Put(Box, 0x146072, new(0, .69f, 1.12f), new(.7f, 1.4f, .1f));
        Put(Box, 0xffcf45, new(.16f, .77f, 1.18f), new(.11f, .11f, .1f));
        for (int side = -1; side <= 1; side += 2)
        {
            Put(Box, 0x244768, new(.9f * side, 1.08f, 1.12f), new(.55f, .68f, .1f));
            Put(Box, 0xffd574, new(.9f * side, 1.08f, 1.18f), new(.38f, .49f, .04f), true);
            Put(Box, 0xe4532d, new(.9f * side, .72f, 1.19f), new(.7f, .11f, .24f));
            Put(Box, 0x1b6269, new(1.35f * side, 1.12f, 0), new(.1f, .86f, .85f));
            Put(Box, 0xffcf66, new(1.41f * side, 1.12f, 0), new(.05f, .56f, .59f));
        }
        for (int i = 0; i < 3; i++)
        {
            float t = (_time * .3f + i / 3f + seed) % 1;
            Put(Gem, 0xfff3e5, new(.83f + t * t, 3.82f + 1.88f * t, -.6f), new(.15f + .63f * t));
        }
        Put(Post, 0x875032, new(-1.7f, 1.92f, .63f), new(.09f, 3.84f, .09f));
        Put(Box, 0xfc4735, new(-2.27f, 3.53f, .64f), new(1.15f, .54f, .08f), roll: Sin(_time * 3) * .09f);
        Put(Box, 0xfff8ce, new(-2.31f, 3.53f, .7f), new(.4f, .26f, .04f));
    }

    private void Mill()
    {
        Put(Tower, 0xffefca, new(0, 1.94f, 0), new(2.32f, 3.88f, 2.32f));
        Put(Post, 0xca623a, new(0, .25f, 0), new(2.48f, .51f, 2.48f));
        Put(Post, 0x1c6979, new(0, 3.64f, 0), new(2.23f, .34f, 2.23f));
        Put(Cone, 0xf4482a, new(0, 4.45f, 0), new(2.61f, 1.5f, 2.61f));
        Put(Box, 0x215977, new(0, .75f, 1.05f), new(.75f, 1.47f, .31f));
        Put(Gem, 0xffca3a, new(0, 5.2f, 0), new(.35f));
        for (int i = 0; i < 4; i++)
        {
            float a = i * PI / 2 - _time * 1.13f + .77f;
            var basePoint = new Vector3(0, 3.14f, 1.35f);
            var direction = new Vector3(-Sin(a), Cos(a), 0);
            var offset = new Vector3(Cos(a), Sin(a), 0) * .23f;
            Put(Box, 0x774635, basePoint + direction * 1.31f, new(.125f, 2.68f, .15f), roll: a);
            Put(Box, 0xfff6da, basePoint + direction * 1.77f + offset, new(.43f, 1.71f, .085f), roll: a);
            Put(Box, 0xf4452d, basePoint + direction * 2.49f + offset, new(.46f, .25f, .1f), roll: a);
        }
        Put(Post, 0x85452b, new(0, 3.14f, 1.46f), new(.59f, .55f, .59f), pitch: PI / 2);
        Put(Gem, 0xffc94d, new(0, 3.14f, 1.75f), new(.42f));
    }
}
