using System.Numerics;
using Duxel.Core;
using Duxel.Game;
using Duxel.Game.PathTracing;

internal static partial class Program
{
    /// <summary>Pictures with a known answer. The CPU and the graphics adapter must both find it.</summary>
    private static void PathTracerTests(bool adapter)
    {
        var mode = Gpu.Mode;
        try
        {
            Gpu.Mode = adapter ? GpuMode.Adapter : GpuMode.Cpu;
            string where = adapter ? "adapter" : "CPU";
            Furnace(where, adapter ? 512 : 256);
            LampLight(where);
            GlassPaths(where);
            PathPictures(where);
        }
        finally
        {
            Gpu.Mode = mode;
        }
    }

    private static void AdapterPaths()
    {
        if (Gpu.IsAvailable)
        {
            PathTracerTests(true);
            SamePaths();
        }
        else Console.WriteLine($"SKIP path tracing on the graphics adapter. {Gpu.Adapter}");
    }

    private static UiMeshGeometry Globe(int rows = 96, int columns = 192)
    {
        var vertices = new List<UiMeshVertex>();
        var indices = new List<uint>();
        for (int r = 0; r <= rows; r++)
            for (int c = 0; c <= columns; c++)
            {
                var (sin, cos) = MathF.SinCos(MathF.PI * r / rows);
                var (y, x) = MathF.SinCos(2 * MathF.PI * c / columns);
                var d = Vector3.Normalize(new Vector3(sin * x, cos, sin * y));
                vertices.Add(new(d, d, new((float)c / columns, (float)r / rows), new UiColor(255, 255, 255)));
            }
        for (int r = 0; r < rows; r++)
            for (int c = 0; c < columns; c++)
            {
                uint i = (uint)(r * (columns + 1) + c), k = i + (uint)columns + 1;
                if (r > 0) indices.AddRange([i, i + 1, k]);
                if (r < rows - 1) indices.AddRange([i + 1, k + 1, k]);
            }
        return new([.. vertices], [.. indices]);
    }

    private static Vector3 Average(PathTracer tracer)
    {
        var picture = new Vector3[tracer.Width * tracer.Height];
        tracer.CopyTo(picture);
        var sum = Vector3.Zero;
        foreach (var color in picture) sum += color;
        return sum / picture.Length;
    }

    /// <summary>A white object under an even sky returns exactly the light that it gets, so nobody can see it.</summary>
    private static void Furnace(string where, int samples)
    {
        var globe = Globe();
        using var tracer = new PathTracer(32, 32)
        {
            Camera = PathCamera.Look(new(0, 0, 5), default, .3f), Sky = PathTracer.Gradient(Vector3.One, Vector3.One), Limit = 0, Soften = 0,
            Bounces = 200, DullBounces = 200, MirrorBounces = 200, GlassBounces = 200
        };
        (string Name, PathMaterial Material)[] kinds =
        [
            ("dull", new(Vector3.One, .5f) { Specular = 0 }), ("smooth plastic", new(Vector3.One, .05f)), ("plastic", new(Vector3.One, .5f)),
            ("rough plastic", new(Vector3.One, 1)), ("polished metal", new(Vector3.One, .02f, 1)), ("metal", new(Vector3.One, .4f, 1)),
            ("rough metal", new(Vector3.One, 1, 1)), ("half metal", new(Vector3.One, .3f, .5f)),
            ("varnish", new(Vector3.One, .6f) { Coat = .8f, CoatRoughness = .2f }), ("varnished metal", new(Vector3.One, .3f, 1) { Coat = 1 }),
            ("clear glass", new(Vector3.One, 0) { Transmission = 1 }), ("frosted glass", new(Vector3.One, .4f) { Transmission = 1 }),
            ("rough glass", new(Vector3.One, .9f) { Transmission = 1 }), ("milky glass", new(Vector3.One, .3f) { Transmission = .5f }),
            ("diamond", new(Vector3.One, .1f) { Transmission = 1, Ior = 2.42f })
        ];
        foreach (var (name, material) in kinds)
        {
            tracer.Begin();
            tracer.Add(globe, Matrix4x4.Identity, material);
            tracer.End();
            tracer.Restart();
            tracer.Render(samples);
            var light = Average(tracer);
            Console.WriteLine($"  {where} {name}: {light.X:F4}");
            Check(Vector3.Distance(light, Vector3.One) < .017f, $"{name} keeps the light on the {where}, got {light}");
        }
        // The edge of the globe is where the view grazes the surface.
        tracer.Camera = PathCamera.Look(new(0, 0, 5), new(.97f, 0, 0), .06f);
        foreach (var (name, material) in kinds)
        {
            tracer.Begin();
            tracer.Add(globe, Matrix4x4.Identity, material);
            tracer.End();
            tracer.Restart();
            tracer.Render(samples);
            var light = Average(tracer);
            Console.WriteLine($"  {where} {name} at the edge: {light.X:F4}");
            Check(Vector3.Distance(light, Vector3.One) < .025f, $"{name} keeps the light at its edge on the {where}, got {light}");
        }
    }

    private static UiMeshGeometry Sheet(float size)
    {
        var mesh = new MeshBuilder();
        mesh.Quad(new(-size, 0, size), new(size, 0, size), new(size, 0, -size), new(-size, 0, -size));
        return mesh.Build();
    }

    /// <summary>The light under a lamp follows from a formula.</summary>
    private static void LampLight(string where)
    {
        foreach (bool round in new[] { false, true })
            foreach (float height in new[] { .3f, 2, 40 })
            {
                var lamp = new PathLight(new(.4f, height, .2f), new(.1f, 0, 0), 2, 1, new(1, .5f, .25f), 100) { IsRound = round };
                using var tracer = new PathTracer(8, 8)
                {
                    Camera = PathCamera.Look(new(0, .1f, .001f), default, .01f), Lights = [lamp], Limit = 0
                };
                tracer.Begin();
                tracer.Add(Sheet(1), Matrix4x4.Identity, new(Vector3.One) { Specular = 0 });
                tracer.End();
                tracer.Render(4096);
                // Add up small pieces of the lamp.
                var forward = Vector3.Normalize(lamp.Target - lamp.Position);
                var right = Vector3.Normalize(Vector3.Cross(forward, Vector3.UnitY));
                var up = Vector3.Cross(right, forward);
                const int steps = 800;
                double sum = 0, area = round ? Math.PI / 2 : 2;
                for (int i = 0; i < steps; i++)
                    for (int j = 0; j < steps; j++)
                    {
                        float a = (i + .5f) / steps - .5f, b = (j + .5f) / steps - .5f;
                        if (round && a * a + b * b > .25f) continue;
                        var to = lamp.Position + right * (a * 2) + up * b;
                        float square = to.LengthSquared(), distance = MathF.Sqrt(square);
                        if (to.Y > 0) sum += to.Y / distance * Math.Max(0, -Vector3.Dot(to, forward) / distance) / square;
                    }
                var expected = lamp.Color * (float)(sum * 2 / (steps * steps) * lamp.Watts / (Math.PI * area) / Math.PI);
                var light = Average(tracer);
                Check(Vector3.Distance(light, expected) < .01f * expected.Length(), $"A {(round ? "round" : "square")} lamp at {height} on the {where}: {light}, not {expected}");
            }
    }

    private static void GlassPaths(string where)
    {
        var picture = new Vector3[64];
        var plain = new Vector3[64];
        // The sheet shows its own place as color, so the picture tells where every ray ends.
        using var tracer = new PathTracer(8, 8) { Camera = PathCamera.Look(new(3, 3, 0), default, .2f), FilterWidth = 0, Caustics = false, Limit = 0 };
        tracer.Surface = (point, material) => material.Kind == 1 ? material with { Emission = point.Position + new Vector3(10) } : material;
        void Show(PathMaterial? glass, UiMeshGeometry? mesh, Matrix4x4 place, Vector3[] target)
        {
            tracer.Begin();
            tracer.Add(Sheet(9), Matrix4x4.Identity, new(Vector3.Zero) { Specular = 0, Kind = 1 });
            if (mesh != null) tracer.Add(mesh, place, glass!.Value);
            tracer.End();
            tracer.Restart();
            tracer.Render(256);
            tracer.CopyTo(target);
        }
        Show(null, null, default, plain);
        var shown = tracer.Camera.Project(new(.1f, 0, .2f), 8, 8, out var pixel);
        Check(shown && Vector3.Distance(plain[(int)pixel.Y * 8 + (int)pixel.X] - new Vector3(10), new(.1f, 0, .2f)) < .13f, $"The camera of the {where} agrees with its projection");
        var clear = new PathMaterial(Vector3.One, 0) { Transmission = 1, Ior = 1 };
        Show(clear, Globe(), Matrix4x4.CreateTranslation(1.5f, 1.5f, 0), picture);
        float worst = picture.Zip(plain, Vector3.Distance).Max();
        Check(worst < .02f, $"Glass that does not bend light is invisible on the {where}, off by {worst}");
        // A thick pane moves the ray sideways by the law of refraction.
        const float thick = .5f;
        Show(clear with { Ior = 1.5f }, MeshBuilder.Cube(), Matrix4x4.CreateScale(20, thick, 20) * Matrix4x4.CreateTranslation(0, 1, 0), picture);
        worst = 0;
        for (int i = 0; i < 64; i++)
        {
            var at = plain[i] - new Vector3(10);
            var direction = Vector3.Normalize(at - new Vector3(3, 3, 0));
            var flat = new Vector3(direction.X, 0, direction.Z);
            float outer = flat.Length(), inner = outer / 1.5f;
            var expected = at + Vector3.Normalize(flat) * thick * (inner / MathF.Sqrt(1 - inner * inner) - outer / MathF.Sqrt(1 - outer * outer));
            // Reflections inside the pane show other places. The ratio of two channels of a single place would hide them, so compare the main part.
            float eta = 1.5f, c = -direction.Y, g = MathF.Sqrt(eta * eta - 1 + c * c), a = (g - c) / (g + c), b = (c * (g + c) - 1) / (c * (g - c) + 1);
            float back = .5f * a * a * (1 + b * b);
            var main = (expected + new Vector3(10)) * (1 - back) * (1 - back);
            // Light that turns around twice inside comes out farther along the same way.
            var step = Vector3.Normalize(flat) * (2 * thick * inner / MathF.Sqrt(1 - inner * inner));
            for (int k = 1; k < 4; k++) main += (expected + step * k + new Vector3(10)) * (1 - back) * (1 - back) * MathF.Pow(back, 2 * k);
            worst = MathF.Max(worst, Vector3.Distance(picture[i], main));
        }
        Check(worst < .2f, $"A pane of glass bends light by Snell's law on the {where}, off by {worst}");
    }

    private static PathTracer Still(int width, int height)
    {
        var tracer = new PathTracer(width, height)
        {
            Camera = PathCamera.Lens(new(2.5f, 2, 5), new(0, .6f, 0), 50, 2.8f, meter: 10),
            Lights = [new(new(-3, 4, 3), default, 2, 2, new(1, .9f, .8f), 400), new(new(4, 2, -1), default, 1, 3, new(.6f, .8f, 1), 200) { IsRound = true }],
            Sky = PathTracer.Gradient(new(.2f, .18f, .15f), new(.4f, .5f, .7f), -.2f, .8f)
        };
        Pose(tracer, 0);
        return tracer;
    }

    private static readonly UiMeshGeometry Round = Globe(32, 64), Block = MeshBuilder.Cube();

    private static void Pose(PathTracer tracer, float x)
    {
        tracer.Begin();
        tracer.Add(Sheet(20), Matrix4x4.Identity, new(new(.6f, .55f, .5f), .6f));
        tracer.Add(Round, Matrix4x4.CreateScale(.6f) * Matrix4x4.CreateTranslation(-1 + x, .6f, 0), new(new(.95f, .7f, .3f), .2f, 1));
        tracer.Add(Round, Matrix4x4.CreateScale(.6f) * Matrix4x4.CreateTranslation(.6f, .6f, .8f), new(new(.9f, 1, .95f), .05f) { Transmission = 1 });
        tracer.Add(Block, Matrix4x4.CreateRotationY(.6f) * Matrix4x4.CreateTranslation(.8f, .5f, -1), new(new(.7f, .1f, .08f), .4f) { Coat = 1, Edge = .08f });
        tracer.End();
    }

    private static void PathPictures(string where)
    {
        const int width = 96, height = 64, pixels = width * height;
        Vector3[] first = new Vector3[pixels], second = new Vector3[pixels], best = new Vector3[pixels], albedo = new Vector3[pixels], normal = new Vector3[pixels];
        double Error(Vector3[] a, Vector3[] b)
        {
            double sum = 0;
            for (int i = 0; i < a.Length; i++) sum += Vector3.DistanceSquared(Vector3.Min(a[i], Vector3.One), Vector3.Min(b[i], Vector3.One));
            return Math.Sqrt(sum / a.Length);
        }
        using var tracer = Still(width, height);
        Throws<InvalidOperationException>(() => tracer.CopyTo(first), "A picture needs samples");
        tracer.Render(16);
        tracer.CopyTo(first, albedo, normal);
        Check(first.All(c => float.IsFinite(c.LengthSquared()) && c.X >= 0 && c.Y >= 0 && c.Z >= 0), $"Every pixel is a color on the {where}");
        Check(albedo.All(c => c.X is >= 0 and <= 1.01f) && normal.All(n => n.Length() < 1.001f), $"Colors and directions for the denoiser stay in range on the {where}");
        tracer.Restart();
        tracer.Render(8);
        tracer.Render(8);
        tracer.CopyTo(second);
        Check(Error(first, second) < 1e-5, $"The same seed gives the same picture on the {where}");
        tracer.Seed = 5;
        tracer.Restart();
        tracer.Render(16);
        tracer.CopyTo(second);
        Check(Error(first, second) > 1e-3, $"Another seed gives other noise on the {where}");
        tracer.Restart();
        tracer.Render(2048);
        tracer.CopyTo(best);
        tracer.Seed = 0;
        tracer.Restart();
        tracer.Render(128);
        tracer.CopyTo(second);
        double few = Error(first, best), many = Error(second, best);
        Console.WriteLine($"  {where}: noise {few:F4} with 16 samples, {many:F4} with 128");
        Check(many < few / 2.2, $"Eight times the samples leave less than half the noise on the {where}: {few} and {many}");
        tracer.Restart();
        tracer.Render(512, .02f);
        tracer.CopyTo(second);
        Console.WriteLine($"  {where}: {tracer.AverageSamples:F0} of {tracer.Samples} samples per pixel, noise {Error(second, best):F4}");
        Check(tracer.AverageSamples < tracer.Samples * .9 && Error(second, best) < few / 1.5, $"Clean pixels stop early on the {where}");

        // A moving ball is as bright as the average of its positions.
        Vector3[] left = new Vector3[pixels], right = new Vector3[pixels];
        tracer.Restart();
        tracer.Render(32);
        Pose(tracer, .5f);
        tracer.Render(32);
        tracer.CopyTo(second);
        tracer.Restart();
        tracer.Render(64);
        tracer.CopyTo(right);
        Pose(tracer, 0);
        tracer.Restart();
        tracer.Render(64);
        tracer.CopyTo(left);
        for (int i = 0; i < pixels; i++) left[i] = (left[i] + right[i]) / 2;
        Check(Error(left, second) * 3 < Error(right, second), $"Samples of several moments blur what moves on the {where}: {Error(left, second)}, {Error(right, second)}");

        // Without rounding the cube has three directions. With it there are more near the edges.
        int Directions(float edge)
        {
            using var cube = new PathTracer(64, 64) { Camera = PathCamera.Look(new(2, 2, 2), default, .5f), FilterWidth = 0 };
            cube.Begin();
            cube.Add(Block, Matrix4x4.Identity, new(new(.5f)) { Edge = edge });
            cube.End();
            cube.Render(64);
            cube.CopyTo(new Vector3[4096], default, normal);
            return normal.Take(4096).Count(n => n.Length() > .1f && MathF.Max(n.X, MathF.Max(n.Y, n.Z)) < .97f);
        }
        int sharp = Directions(0), rounded = Directions(.1f);
        Check(sharp == 0 && rounded > 100, $"Edges look round on the {where}: {sharp}, {rounded}");
        Throws<ArgumentException>(() => { tracer.Begin(); tracer.Add(Block, Matrix4x4.Identity, default); }, "A material without values is refused");
    }

    /// <summary>The adapter and the CPU follow the same paths.</summary>
    private static void SamePaths()
    {
        const int width = 96, height = 64;
        Vector3[] one = new Vector3[width * height], other = new Vector3[width * height];
        var mode = Gpu.Mode;
        try
        {
            foreach (var target in new[] { one, other })
            {
                Gpu.Mode = target == one ? GpuMode.Adapter : GpuMode.Cpu;
                using var tracer = Still(width, height);
                tracer.Render(64);
                tracer.CopyTo(target);
            }
        }
        finally
        {
            Gpu.Mode = mode;
        }
        int off = one.Zip(other).Count(p => Vector3.Distance(p.First, p.Second) > .02f * (.1f + p.First.Length()));
        var mean = one.Aggregate(Vector3.Zero, (a, b) => a + b) / one.Length - other.Aggregate(Vector3.Zero, (a, b) => a + b) / one.Length;
        Console.WriteLine($"  {off} of {one.Length} pixels differ by more than 2 % between adapter and CPU, on average {mean.Length():F6}");
        Check(off < one.Length / 20 && mean.Length() < 2e-3f, "The adapter paints the picture of the CPU");
    }
}
