using System.Numerics;
using Duxel.Core;
using static System.MathF;
using static System.Numerics.Vector3;

namespace Duxel.Game;

public enum FilmGlobeStyle { Rock, Ocean, Star }

/// <summary>A procedural celestial body for a scientific illustration. Radius and center are in frame
/// coordinates. Rotation is around the local polar axis. All terrain is fixed to the mesh during a turn.</summary>
public sealed class FilmGlobe
{
    private readonly FilmGlobeStyle _style;
    private readonly Vector3 _offset;
    private readonly FilmPainter _painter = new();
    private UiMeshGeometry? _mesh;

    public FilmGlobe(FilmGlobeStyle style, int seed = 0)
    {
        if (!Enum.IsDefined(style)) throw new ArgumentOutOfRangeException(nameof(style));
        _style = style;
        var random = new Random(seed);
        _offset = new Vector3(random.NextSingle(), random.NextSingle(), random.NextSingle()) * 59;
    }

    public void Draw(FilmCanvas canvas, Vector2 center, float radius, float rotation, float tilt,
        UiColor surface, UiColor tint)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        if (!float.IsFinite(center.LengthSquared() + rotation + tilt) || !(radius is >= 0 and <= 6_400_000))
            throw new ArgumentOutOfRangeException(nameof(radius));
        float extent = radius * (_style == FilmGlobeStyle.Rock ? 1.38f : 1.01f);
        int w = canvas.Target.Width, h = canvas.Target.Height;
        if (radius < .01f || surface.Rgba < 1u << 24 || center.X + extent < 0 || center.Y + extent < 0 ||
            center.X - extent >= w || center.Y - extent >= h) return;
        // Fixed-size tiles can move without reallocating a supersampled surface on every frame.
        int side = (int)Ceiling(extent * 2 + 2);
        int width = Math.Min(side, w), height = Math.Min(side, h);
        int left = Math.Clamp((int)MathF.Floor(center.X - width * .5f), 0, w - width);
        int top = Math.Clamp((int)MathF.Floor(center.Y - height * .5f), 0, h - height);
        float x = center.X - left, y = center.Y - top;
        var camera = new Camera3D(new(left, top, width, height), UnitZ * 6, Zero, UnitY,
            Matrix4x4.CreateOrthographicOffCenter(-x / radius, (width - x) / radius, (y - height) / radius, y / radius, .1f, 14));
        var world = Matrix4x4.CreateRotationY(rotation) * Matrix4x4.CreateRotationZ(-tilt);
        var local = Matrix4x4.Transpose(world);
        var light = Lighting3D.Daylight with { ToLight = new(-.83f, .85f, .31f) };
        if (_style == FilmGlobeStyle.Rock)
            light = light with { ShadowMap = light.SunShadows(Zero, 2.95f, .92f, 512) };
        static Vector3 Rgb(uint c) => new Vector3(c & 255, c >> 8 & 255, c >> 16 & 255) / 255;
        var lit = Rgb(surface.Rgba);
        var dark = Rgb(tint.Rgba);
        float opacity = (surface.Rgba >> 24) / 255f;
        Vector4 Paint(in UiMeshFragment f, in UiMeshView view, float visible)
        {
            var q = TransformNormal(f.Position, local);
            var result = _style switch
            {
                FilmGlobeStyle.Rock => Stone(q, f.Normal, view.ToLight, visible, lit, dark),
                FilmGlobeStyle.Star => Plasma(q, f.Normal, lit, dark),
                _ => Sea(q, f.Normal, lit, dark)
            };
            return new(result, opacity);
        }
        _painter.Draw(canvas, _mesh ??= Build(), camera, light, 0, true, world, shader: Paint);
    }

    private UiMeshGeometry Build()
    {
        var builder = new FilmMeshBuilder();
        if (_style != FilmGlobeStyle.Rock)
            builder.Oval(Zero, One, 0xffffff, rings: 96, sides: 192);
        else
            builder.Patch(136, 272, (u, v) =>
            {
                float a = (v - .5f) * (PI - .0002f);
                var n = new Vector3(Sin(u) * Cos(a), Sin(a), Cos(u) * Cos(a));
                var p = n * 2.43f + _offset;
                float height = .986f + .187f * Noise(p) + .062f * Noise(p * 2.73f) +
                    .023f * Noise(p * 6.91f) + .012f * Noise(p * 15.9f) + .007f * Noise(p * 29.22f);
                return n * new Vector3(.698f, 1.021f, .733f) * height;
            }, 0xffffff);
        return builder.Build();
    }

    private Vector3 Stone(Vector3 q, Vector3 n, Vector3 sun, float visible, Vector3 lit, Vector3 dark)
    {
        var p = q * 31 + _offset;
        float grain = .36f * Noise(p) + .42f * Noise(p * 4.26f) + .36f * Noise(p * 9.14f);
        float facing = MathF.Max(0, Dot(n, sun));
        float rim = 1 - MathF.Abs(n.Z);
        float a = Sqrt(facing) * (.17f + .83f * visible);
        Vector3 baseColor = Vector3.Lerp(dark, lit, .089f + .89f * a);
        var bounce = new Vector3(.093f, .18f, .31f) * MathF.Max(0, -n.X * .43f - n.Y * .47f);
        return (baseColor + bounce) * (1 + .63f * grain)
            + new Vector3(.25f, .49f, .82f) * (rim * rim * .29f);
    }

    private Vector3 Plasma(Vector3 q, Vector3 n, Vector3 lit, Vector3 dark)
    {
        var p = q * 9 + _offset;
        float cell = .29f * Noise(p) + .18f * Noise(p * 2.31f) + .13f * Noise(p * 6.84f);
        return Vector3.Lerp(dark, lit, .21f + .86f * Sqrt(MathF.Abs(n.Z)) + cell);
    }

    private Vector3 Sea(Vector3 q, Vector3 n, Vector3 lit, Vector3 dark)
    {
        // Low light rakes across a thin band of clouds before it reaches the night side.
        var p = q * 6 + _offset;
        float warp = Noise(p);
        float land = Noise(p * 2.5f) + .63f * warp + .28f * Noise(p * 11.2f);
        float haze = Noise(p * new Vector3(3.11f, 9.83f, 2.28f) + new Vector3(0, warp, 0)) +
            .37f * Noise(p * 19.6f) + .2f * Noise(p * 63.72f);
        float clouds = Sat((haze - .061f) * 1.77f);
        float z = MathF.Abs(n.Z);
        float sun = MathF.Max(.035f, 1 - n.X * n.X * 6);
        float air = Exp(-z * 8.85f);
        float glint = Exp(-z * 15) * sun;
        var baseColor = dark * (.93f + .14f * warp) + new Vector3(.021f,.083f,.054f) * Sat(land * 4.5f);
        float city = Sat((Noise(p * 112) - .586f) * 3.8f) * Sat(1 - MathF.Abs(land - .12f) * 5.1f);
        return baseColor + new Vector3(1, .66f, .24f) * city * (1 - clouds)
            + lit * (air * 1.33f + (.19f + .63f * air) * clouds)
            + new Vector3(1.3f, .56f, .221f) * (glint + .59f * clouds * air * sun);
    }

    private static float Sat(float v) => Math.Clamp(v, 0, 1);

    private static float Noise(Vector3 p)
    {
        var cell = new Vector3(MathF.Floor(p.X), MathF.Floor(p.Y), MathF.Floor(p.Z));
        var t = p - cell;
        t = t * t * (new Vector3(3) - 2 * t);
        const uint dx = 0x8da6b343, dy = 0xd8163841, dz = 0xcb1ab31f;
        static float Value(uint i)
        {
            i ^= i >> 16;
            i = unchecked(i * 0x7feb352d);
            i ^= i >> 15;
            i = unchecked(i * 0x846ca68b);
            return unchecked((int)(i ^ (i >> 16))) * (1f / 2147483648f);
        }
        static float Slice(uint i, Vector3 t) => float.Lerp(
            float.Lerp(Value(i), Value(unchecked(i + dx)), t.X),
            float.Lerp(Value(unchecked(i + dy)), Value(unchecked(i + dy + dx)), t.X), t.Y);
        uint i = unchecked((uint)(int)cell.X * dx + (uint)(int)cell.Y * dy + (uint)(int)cell.Z * dz);
        return float.Lerp(Slice(i, t), Slice(unchecked(i + dz), t), t.Z);
    }
}
