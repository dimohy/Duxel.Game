using System.Buffers;
using System.Numerics;
using Duxel.Core;

namespace Duxel.Game;

/// <summary>Seekable orbital disc and mineral aggregate. Shadow and color passes share the same particle positions.</summary>
public sealed class FilmParticleCloud
{
    private readonly record struct Particle(Vector3 Source, Vector3 Rest, float Size, float Speed, float Tint);
    private readonly record struct Sample(Vector3 Center, float Radius, float Tint, int Id);
    private static readonly Vector3 Light = Vector3.Normalize(new(-.63f, -.76f, .29f));
    private static readonly Vector3 Right = Vector3.Normalize(Vector3.Cross(Vector3.UnitZ, Light));
    private static readonly Vector3 Up = Vector3.Cross(Light, Right);
    private static readonly Vector3 Half = Vector3.Normalize(Light + Vector3.UnitZ);
    private readonly Particle[] _points;
    private readonly Sample[] _sorted;

    public FilmParticleCloud(int count, int seed)
    {
        if (count is < 1 or > 30_000) throw new ArgumentOutOfRangeException(nameof(count));
        _points = new Particle[count];
        _sorted = new Sample[count];
        var rng = new Random(seed);
        for (int i = 0; i < count; ++i)
        {
            float angle = rng.NextSingle() * MathF.Tau, r = .12f + .88f * MathF.Sqrt(rng.NextSingle());
            float z = rng.NextSingle() * 2 - 1;
            float plane = MathF.Sqrt(1 - z * z);
            Vector3 source = new(MathF.Cos(angle) * r, (rng.NextSingle() - .5f) * .16f, MathF.Sin(angle) * r);
            Vector3 rest = new(MathF.Cos(angle) * plane, z, MathF.Sin(angle) * plane);
            _points[i] = new(source, rest * (.225f + .094f * rng.NextSingle()),
                .003f + .024f * MathF.Pow(rng.NextSingle(), 3.4f), .89f / MathF.Pow(.45f + r, 1.5f), rng.NextSingle());
        }
    }

    public void Draw(FilmCanvas canvas, double seconds, float radius, float convergence, UiColor color, UiColor tint)
    {
        if (!(radius > 0 && float.IsFinite(radius))) throw new ArgumentOutOfRangeException(nameof(radius));
        if (!float.IsFinite((float)seconds)) throw new ArgumentOutOfRangeException(nameof(seconds));
        if (!(convergence is >= 0 and <= 1)) throw new ArgumentOutOfRangeException(nameof(convergence));
        if (!Matrix3x2.Invert(canvas.Transform, out var inverse)) return;
        var scale = new Vector2(canvas.Transform.M11, canvas.Transform.M12).Length() * radius;
        if (!(scale > 0 && float.IsFinite(scale))) return;
        float t = (float)seconds;
        var tilt = Matrix4x4.CreateRotationX(.49f) * Matrix4x4.CreateRotationZ(-.25f);
        var spin = Matrix4x4.CreateRotationY(t * .454f) * tilt;
        for (int i = 0; i < _points.Length; ++i)
        {
            var p = _points[i];
            var orbit = Vector3.Transform(p.Source, Matrix4x4.CreateRotationY(t * p.Speed) * tilt);
            var pos = Vector3.Lerp(orbit, Vector3.Transform(p.Rest, spin), convergence);
            _sorted[i] = new(pos, p.Size, p.Tint, i);
        }
        Array.Sort(_sorted, static (a, b) => a.Center.Z == b.Center.Z ?
            a.Id.CompareTo(b.Id) : a.Center.Z.CompareTo(b.Center.Z));
        int width = scale > 320 ? 1024 : 512;
        // Zoom the light frustum in as material gathers. Rebuild on every seek, including backward seeks.
        float density = (width - 4) * .5f / (1.06f - .70f * convergence);
        float[] map = ArrayPool<float>.Shared.Rent(width * width);
        try
        {
            Array.Fill(map, float.NegativeInfinity, 0, width * width);
            foreach (var p in _sorted) Cast(p, width, density, map);
            var first = UiOffscreenSurface.Unpack(color);
            var last = UiOffscreenSurface.Unpack(tint);
            foreach (var p in _sorted)
                DrawParticle(canvas, inverse, radius, scale, p, Vector4.Lerp(first, last, p.Tint), width, density, map);
        }
        finally
        {
            ArrayPool<float>.Shared.Return(map);
        }
    }

    private static Vector2 Project(Vector3 p, int width, float density) =>
        new Vector2(Vector3.Dot(p, Right), Vector3.Dot(p, Up)) * density + new Vector2(width * .5f);

    private static void Cast(Sample p, int width, float density, float[] map)
    {
        var c = Project(p.Center, width, density);
        float r = p.Radius * density;
        int maxY = Math.Min((int)(c.Y + r), width - 1), maxX = Math.Min((int)(c.X + r), width - 1);
        float depth = Vector3.Dot(p.Center, Light);
        for (int y = Math.Max((int)(c.Y - r), 0); y <= maxY; ++y)
        {
            float dy = y + .5f - c.Y;
            for (int x = Math.Max((int)(c.X - r), 0); x <= maxX; ++x)
            {
                float dx = x + .5f - c.X;
                float sq = r * r - dy * dy - dx * dx;
                if (sq <= 0) continue;
                ref var d = ref map[y * width + x];
                d = MathF.Max(d, depth + MathF.Sqrt(sq) / density);
            }
        }
    }

    private static float Visibility(Vector3 surface, int width, float density, float[] map)
    {
        var point = Project(surface, width, density) - new Vector2(.5f);
        int x = (int)point.X, y = (int)point.Y;
        if ((uint)x >= (uint)(width - 1) || (uint)y >= (uint)(width - 1)) return 1;
        int i = y * width + x;
        float depth = Vector3.Dot(surface, Light) + 1.4f / density;
        float Test(int j) => depth > map[j] ? 1 : 0;
        return float.Lerp(float.Lerp(Test(i), Test(i + 1), point.X - x),
            float.Lerp(Test(i + width), Test(i + width + 1), point.X - x), point.Y - y);
    }

    private static void DrawParticle(FilmCanvas canvas, Matrix3x2 inverse, float radius, float scale,
        Sample p, Vector4 color, int width, float density, float[] map)
    {
        float perspective = 4 / (4 - p.Center.Z);
        float r = radius * perspective * p.Radius;
        float size = scale * perspective * p.Radius;
        var origin = new Vector2(p.Center.X, p.Center.Y) * (radius * perspective);
        var c = Vector2.Transform(origin, canvas.Transform);
        Vector2 extent = new Vector2(new Vector2(canvas.Transform.M11, canvas.Transform.M21).Length(),
            new Vector2(canvas.Transform.M12, canvas.Transform.M22).Length()) * (1.083f * r) + Vector2.One;
        var target = canvas.Target;
        var pixels = target.Colors;
        int x0 = (int)Math.Clamp(c.X - extent.X, 0, target.Width), y0 = (int)Math.Clamp(c.Y - extent.Y, 0, target.Height);
        int x1 = (int)Math.Clamp(c.X + extent.X, 0, target.Width), y1 = (int)Math.Clamp(c.Y + extent.Y, 0, target.Height);
        float phase = p.Tint * 33;
        for (int y = y0; y < y1; ++y)
        for (int x = x0; x < x1; ++x)
        {
            var uv = Vector2.TransformNormal(new Vector2(x + .5f, y + .5f) - c, inverse) / r;
            float u = uv.X, v = uv.Y;
            float vein = MathF.Sin(5 * u + 3 * v + phase);
            float grain = MathF.Cos(8 * v - 2 * u - phase);
            float edge = 1 + .057f * vein + .025f * grain;
            float coverage = Math.Clamp(.5f + size * (edge - uv.Length()), 0, 1) * Math.Min(size * 2, 1);
            if (coverage <= 0) continue;
            float z = MathF.Sqrt(MathF.Max(0, edge * edge - uv.LengthSquared()));
            var surface = p.Center + p.Radius * new Vector3(u, v, z);
            float visibility = Visibility(surface, width, density, map);
            float chip = MathF.Sin(15 * u - 11 * v + 7 * z + phase);
            var normal = Vector3.Normalize(new Vector3(u + .17f * grain, v + .18f * chip, z + .09f * vein));
            float cosine = MathF.Max(0, Vector3.Dot(Light, normal));
            float diffuse = visibility * cosine * (.97f + .15f * vein + .13f * chip);
            float specular = Math.Max(0, Vector3.Dot(Half, normal));
            specular *= specular;
            specular *= specular;
            specular *= specular;
            specular *= specular;
            float highlight = visibility * specular * specular * .76f;
            float rim = Math.Clamp(.75f * u + .3f * v - .24f * z, 0, 1);
            float ambient = .108f + .068f * (1 - z) + .073f * visibility;
            Vector4 lit = new(
                color.X * (ambient + diffuse * 1.17f) + highlight + .041f * rim,
                color.Y * (ambient + diffuse * 1.05f) + highlight + .112f * rim,
                color.Z * (ambient + diffuse * .94f) + .94f * highlight + .175f * rim,
                color.W);
            FilmCanvas.Paint(ref pixels[y * target.Width + x], UiOffscreenSurface.Pack(lit), coverage);
        }
    }
}
