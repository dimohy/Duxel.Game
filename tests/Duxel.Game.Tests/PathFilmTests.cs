using System.Numerics;
using Duxel.Core;
using Duxel.Game;
using Duxel.Game.Content;
using Duxel.Game.PathTracing;

internal static partial class Program
{
    /// <summary>What surrounds the path tracer: patterns, view colors, denoising and film frames.</summary>
    private static void PathFilmTests()
    {
        float low = 1, high = 0, slip = 0;
        double sum = 0;
        for (int i = 0; i < 20000; i++)
        {
            var at = new Vector3(i * .137f % 31 - 15, i * .0713f % 17 - 9, i * .391f % 23);
            float value = SurfaceNoise.Layers(at);
            low = MathF.Min(low, value);
            high = MathF.Max(high, value);
            sum += value;
            if (i % 100 != 0) continue;
            // Go a short way along the slope and see whether the pattern rises as much.
            var rise = SurfaceNoise.Rise(at, 3);
            var step = new Vector3(.6f, -.48f, .64f) * .002f;
            slip = MathF.Max(slip, MathF.Abs(SurfaceNoise.Layers(at + step, 3) - SurfaceNoise.Layers(at - step, 3) - 2 * Vector3.Dot(rise, step)));
        }
        Check(low > 0 && high < 1 && high - low > .5f && Math.Abs(sum / 20000 - .5) < .02, $"Layers of noise stay between 0 and 1: {low} to {high}, on average {sum / 20000}");
        Check(slip < 2e-4f, $"The rise of the noise tells how it changes, off by {slip}");
        Check(SurfaceNoise.Perlin(new(3, -4, 5)) == 0 && SurfaceNoise.Layers(new(-2.5f, 1, 7), 0) == .5f, "Noise has its zeros at whole numbers");

        // Points of the original table of AgX. The last three lie outside sRGB.
        (Vector3 Light, Vector3 Shown)[] views =
        [
            (Vector3.Zero, Vector3.Zero), (new(100), Vector3.One),
            (new(.156f, .091699f, .011093f), new(.42463f, .31175f, .044293f)),
            (new(2.7829f, .97709f, .26656f), new(.915f, .75485f, .65186f)),
            (new(.10334f, .010979f, .012537f), new(.32845f, .08208f, .080956f)),
            (new(.0032944f, .27456f, .00095421f), new(.1462f, .52988f, 0f)),
            (new(.23673f, .08482f, .0056919f), new(.51649f, .30394f, 0f)),
            (new(-.018665f, .025405f, .20273f), new(0f, .23025f, .44506f)),
            (new(-.080765f, .21067f, -.0058839f), new(0f, .44988f, .22206f)),
            (new(.4703f, .47026f, -.029282f), new(.66659f, .63593f, 0f)),
        ];
        foreach (var (light, shown) in views)
        {
            var got = FilmView.AgX(light);
            Check(Vector3.Distance(got, shown) < (light.X < 0 || light.Z < 0 ? .02f : .002f), $"AgX shows {light} as {shown}, not {got}");
        }
        Check(Vector3.Distance(FilmView.AgX(new(.18f), 1.4f), FilmView.AgX(new(.18f))) < 1e-4f && FilmView.AgX(new(.02f), 1.2f).X < FilmView.AgX(new(.02f)).X
            && FilmView.AgX(new(2), 1.2f).X > FilmView.AgX(new(2)).X, "Contrast turns around middle grey");
        Check(FilmView.AgX(new(-1, float.MaxValue, 0)) is { X: >= 0 and <= 1, Y: >= 0 and <= 1, Z: >= 0 and <= 1 } && FilmView.Srgb(new(-1, .5f, 9)) is { X: 0, Z: 1 },
            "Views stay between 0 and 1");
        for (float last = -1, x = .0001f; x < 200; x *= 1.1f)
        {
            float y = FilmView.AgX(new(x)).Y;
            if (y < last) throw new InvalidOperationException($"AgX gets darker at {x}");
            last = y;
        }

        FilmFrames();
        BumpsAndEdges();
        ManyLists();
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DUXEL_OIDN"))) Denoisers();
        else Console.WriteLine("SKIP denoiser, DUXEL_OIDN is not set.");
    }

    private static void FilmFrames()
    {
        const int width = 48, height = 32;
        var format = new FilmFormat(width, height, 10, 8);
        using var picture = new FilmPathTracer(width, height, (tracer, seconds) => Pose(tracer, (float)seconds)) { Samples = 32, Noise = 0 };
        picture.Tracer.Camera = PathCamera.Look(new(0, 1, 6), new(0, .6f, 0), .6f);
        picture.Tracer.Lights = [new(new(-3, 4, 3), default, 2, 2, Vector3.One, 400)];
        var film = new Film(format, [new("first", 0, .4), new("second", .4, .8)], new Dictionary<string, FilmDraw> { ["first"] = picture.Draw, ["second"] = picture.Draw });
        byte[] Frame(int index) => film.Preview(index).RgbaPixels.ToArray();
        int Difference(byte[] a, byte[] b) => a.Zip(b, (p, q) => Math.Abs(p - q)).Sum();
        var start = Frame(0);
        Check(start.Where((_, i) => i % 4 == 3).All(a => a == 255) && start.Distinct().Count() > 40, "A path traced scene is a picture in the film");
        Check(Frame(0).SequenceEqual(start), "The same frame looks the same every time");
        Check(Frame(4).SequenceEqual(start), "A scene begins at its own zero");
        var third = Frame(3);
        Check(Difference(start, third) > 2000, "The film frame follows its time");
        picture.Shutter = 1;
        picture.Moments = 8;
        var blurred = Frame(3);
        Check(Frame(3).SequenceEqual(blurred), "Motion blur looks the same every time");
        // The frame is the average of its moments in linear light.
        picture.Samples = 1024;
        var target = new UiOffscreenSurface(width, height);
        var light = new Vector3[width * height];
        float[] Linear(double seconds)
        {
            picture.Draw(target, seconds, .8);
            picture.Tracer.CopyTo(light);
            return [.. light.Select(c => c.Y)];
        }
        var open = Linear(.5);
        picture.Shutter = 0;
        var middle = Linear(.5);
        var mean = new float[open.Length];
        for (int i = 0; i < 8; i++)
        {
            var moment = Linear(.5 + ((i + .5) / 8 - .5) * .8);
            for (int k = 0; k < mean.Length; k++) mean[k] += moment[k] / 8;
        }
        double toMean = open.Zip(mean, (a, b) => Math.Abs(a - b)).Average(), toMiddle = open.Zip(middle, (a, b) => Math.Abs(a - b)).Average();
        Check(toMean < .5 * toMiddle, $"An open shutter mixes the moments of its frame: {toMean:F4} from their average, {toMiddle:F4} from a sharp frame");
        List<double> times = [];
        using (var first = new FilmPathTracer(8, 8, (tracer, seconds) => { times.Add(seconds); Pose(tracer, (float)seconds); }) { Shutter = .5f, Samples = 8 })
            first.Draw(new UiOffscreenSurface(8, 8), 0, .1);
        Check(times.Count == 8 && times.Min() == 0 && times.Max() > .02, "No moment lies before the scene");
        bool broken = true;
        using (var second = new FilmPathTracer(8, 8, (tracer, seconds) =>
        {
            if (broken)
            {
                tracer.Begin();
                throw new ArithmeticException();
            }
            Pose(tracer, (float)seconds);
        }) { Samples = 8 })
        {
            Throws<ArithmeticException>(() => second.Draw(new UiOffscreenSurface(8, 8), 0, .1), "An error of the scene is shown");
            broken = false;
            second.Draw(new UiOffscreenSurface(8, 8), 0, .1);
        }
        picture.Shutter = 2;
        Throws<Exception>(() => Frame(3), "A shutter cannot stay open longer than a frame");
        Throws<ArgumentException>(() => picture.Draw(new UiOffscreenSurface(8, 8), 0, .1), "The target needs the size of the picture");
    }

    private static void BumpsAndEdges()
    {
        var directions = new Vector3[32 * 32];
        var other = new Vector3[directions.Length];
        void Show(Action<PathTracer> add, Func<PathPoint, PathMaterial, PathMaterial>? surface, Vector3 eye, Vector3[] target)
        {
            using var tracer = new PathTracer(32, 32) { Camera = PathCamera.Look(eye, default, .45f, new(.1f, 1, .2f)), FilterWidth = 0, Surface = surface };
            tracer.Begin();
            add(tracer);
            tracer.End();
            tracer.Render(16);
            tracer.CopyTo(new Vector3[target.Length], default, target);
        }
        // The sheet is turned by a quarter and made twice as large, so half the slope is left.
        var place = Matrix4x4.CreateScale(2) * Matrix4x4.CreateRotationZ(MathF.PI / 2);
        Show(t => t.Add(Sheet(1), place, new(new(.5f))), (_, material) => material with { Bump = new(.5f, 0, 0) }, new(-3, .5f, .4f), directions);
        var expected = Vector3.Normalize(new Vector3(-1, -.25f, 0));
        var worst = directions.Max(n => Vector3.Distance(n, expected));
        Check(worst < 1e-3f, $"Bumps turn with their mesh: {directions[500]}, not {expected}");
        // From behind, the same bumps go the other way. A given direction may lie on either side.
        Show(t => t.Add(Sheet(1), place, new(new(.5f))), (_, material) => material with { Bump = new(.5f, 0, 0) }, new(3, .5f, .4f), other);
        worst = other.Max(n => Vector3.Distance(n, -expected));
        Check(worst < 1e-3f, $"Bumps are hollows from behind: {other[500]}, not {-expected}");
        foreach (float side in new[] { -3f, 3f })
        {
            Show(t => t.Add(Sheet(1), place, new(new(.5f))), (_, material) => material with { Normal = expected * 2 }, new(side, .5f, .4f), other);
            worst = other.Max(n => Vector3.Distance(n, side < 0 ? expected : -expected));
            Check(worst < 1e-3f, $"A given direction works on both sides: {other[500]}");
        }

        // Smooth varnish hides the bumps below it, also where they turn away from the reflected light.
        Vector3[] Varnished(Vector3 bump)
        {
            using var tracer = new PathTracer(32, 32)
            {
                Camera = PathCamera.Look(new(-3, .8f, 0), default, .3f), FilterWidth = 0, Sky = PathTracer.Gradient(new(.2f), new(1)),
                Lights = [new(new(3, 1, 0), default, 1, 1, Vector3.One, 100)], Surface = (point, material) => material with { Bump = bump, CoatNormal = point.Mesh }
            };
            tracer.Begin();
            tracer.Add(Sheet(1), Matrix4x4.CreateScale(4), new(Vector3.Zero, .5f) { Specular = 0, Coat = 1, CoatRoughness = .2f });
            tracer.End();
            tracer.Render(64);
            var picture = new Vector3[32 * 32];
            tracer.CopyTo(picture);
            return picture;
        }
        var smooth = Varnished(Vector3.Zero);
        foreach (var bump in new Vector3[] { new(1.5f, 0, 0), new(-1.5f, 0, 0), new(0, 0, 1.5f) })
        {
            double rough = Varnished(bump).Average(c => c.Y), even = smooth.Average(c => c.Y);
            Check(even > .05 && Math.Abs(rough / even - 1) < .02, $"Smooth varnish hides bumps: {rough} and {even}");
        }

        // Two mirrors that face each other lead to a wall. Its direction must arrive whole.
        Show(t =>
        {
            var mirror = new PathMaterial(new(.4f), 0, 1);
            t.Add(Block, Matrix4x4.CreateScale(1, 20, 20) * Matrix4x4.CreateTranslation(-2, 0, 0), mirror);
            t.Add(Block, Matrix4x4.CreateScale(1, 20, 20) * Matrix4x4.CreateTranslation(2, 0, 0), mirror);
            t.Add(Block, Matrix4x4.CreateScale(20, 20, 1) * Matrix4x4.CreateTranslation(0, 0, -14), new(new(.5f)));
        }, null, new(1, 0, 2), other);
        // A few samples leave through the blurry rim of a reflection.
        Check(other.Average(n => n.Length()) > .99 && other.Min(n => n.Length()) > .8f, $"Mirrors keep the directions for the denoiser: {other.Average(n => n.Length())}, at least {other.Min(n => n.Length())}");
        // The size of the mesh does not matter for the rounding.
        var small = MeshBuilder.Cube();
        var turn = Matrix4x4.CreateRotationX(.4f);
        Show(t => t.Add(Block, turn, new(new(.5f)) { Edge = .1f }), null, new(2, 2, 2), directions);
        Show(t =>
        {
            t.Add(small, Matrix4x4.CreateScale(.01f) * Matrix4x4.CreateTranslation(50, 0, 0), new(new(.5f)) { Edge = .001f });
            t.Add(new([.. small.Vertices.ToArray().Select(v => v with { Position = v.Position * 8 })], small.Indices), Matrix4x4.CreateScale(.125f) * turn, new(new(.5f)) { Edge = .1f });
        }, null, new(2, 2, 2), other);
        worst = directions.Zip(other, Vector3.Distance).Max();
        Check(worst < .02f, $"Rounded edges keep their width when the mesh is scaled, off by {worst}");
        // One that is longer in one direction and then turned.
        var flat = Matrix4x4.CreateScale(.25f, 1, 1) * Matrix4x4.CreateRotationZ(.8f) * Matrix4x4.CreateRotationY(.5f);
        var wide = new UiMeshGeometry([.. small.Vertices.ToArray().Select(v => v with { Position = v.Position * new Vector3(.25f, 1, 1) })], small.Indices);
        Show(t => t.Add(small, flat, new(new(.5f)) { Edge = .06f }), null, new(1.6f, 1.2f, 1.6f), directions);
        Show(t => t.Add(wide, Matrix4x4.CreateRotationZ(.8f) * Matrix4x4.CreateRotationY(.5f), new(new(.5f)) { Edge = .06f }), null, new(1.6f, 1.2f, 1.6f), other);
        worst = directions.Zip(other, Vector3.Distance).Max();
        Check(worst < .02f, $"Rounded edges keep their width when the mesh is stretched, off by {worst}");
    }

    /// <summary>Lists that change in every way must show the same as a new tracer.</summary>
    private static void ManyLists()
    {
        const int size = 24, pixels = size * size;
        var camera = PathCamera.Look(new(0, 1.5f, 4), default, .7f);
        PathTracer New() => new(size, size) { Camera = camera, Sky = PathTracer.Gradient(new(.2f), new(1)), FilterWidth = 1 };
        Vector3[] Show(PathTracer tracer, Action<PathTracer> add)
        {
            tracer.Begin();
            add(tracer);
            tracer.End();
            tracer.Restart();
            tracer.Render(16);
            var picture = new Vector3[pixels];
            tracer.CopyTo(picture);
            return picture;
        }
        bool Same(Vector3[] a, Vector3[] b) => a.Zip(b, Vector3.Distance).Max() < 1e-4f;
        var bones = new UiMeshGeometry([.. Block.Vertices.ToArray().Select(v => v with { Joints = 0x100, Weights = new(v.Position.Y > 0 ? 0 : 1, v.Position.Y > 0 ? 1 : 0, 0, 0) })], Block.Indices);
        void Scene(PathTracer tracer, int step)
        {
            tracer.Add(Round, Matrix4x4.CreateScale(.5f) * Matrix4x4.CreateTranslation(-1, 0, 0), new(new(.9f, .3f, .2f)));
            Matrix4x4[] joints = [Matrix4x4.Identity, Matrix4x4.CreateTranslation(.1f * step, 0, 0)];
            if (step % 3 != 2) tracer.Add(bones, Matrix4x4.CreateTranslation(.2f, 0, -.5f), new(new(.3f, .7f, .9f)) { Edge = .1f }, joints: joints);
            // A new mesh every time, and one that shrinks.
            tracer.Add(Globe(20 + step, 40), Matrix4x4.CreateScale(.4f) * Matrix4x4.CreateTranslation(1.2f, 0, .3f), new(new(.8f), .2f, 1) { Edge = .05f });
            tracer.Add(Block, Matrix4x4.CreateScale(1 - step * .02f) * Matrix4x4.CreateTranslation(.3f, -.9f, .8f), new(new(.5f, .8f, .3f)) { Edge = .06f });
        }
        using var one = New();
        int different = 0;
        for (int step = 0; step < 40; step++)
        {
            var picture = Show(one, t => Scene(t, step));
            if (step % 4 != 3) continue;
            using var fresh = New();
            if (!Same(picture, Show(fresh, t => Scene(t, step)))) different++;
        }
        Check(different == 0, $"{different} of 10 lists with moving joints, new meshes and new sizes differ from a new tracer");

        one.Begin();
        one.Add(Block, Matrix4x4.Identity, new(new(.5f)));
        Throws<ArgumentException>(() => one.Add(Block, Matrix4x4.CreateScale(1, 0, 1), new(new(.5f))), "A flat object is refused");
        using (var fresh = New()) Check(Same(Show(one, t => Scene(t, 1)), Show(fresh, t => Scene(t, 1))), "A new list can begin after an error");

        // Pixels that were clean get samples again.
        one.Restart();
        one.Render(256, .1f);
        double before = one.AverageSamples;
        one.Render(8);
        Check(before < 256 && Math.Abs(one.AverageSamples - before - 8) < .01, $"Every pixel gets more samples after a clean picture: {before}, {one.AverageSamples}");
        one.Render(2048, .02f);
        Check(one.AverageSamples > before + 40, $"Less noise needs more samples: {before}, {one.AverageSamples}");
    }

    private static void Denoisers()
    {
        const int width = 96, height = 64;
        Vector3[] best = new Vector3[width * height], noisy = new Vector3[best.Length], albedo = new Vector3[best.Length], normal = new Vector3[best.Length];
        using var tracer = Still(width, height);
        tracer.Render(2048);
        tracer.CopyTo(best);
        tracer.Restart();
        tracer.Render(16);
        tracer.CopyTo(noisy);
        double Error(Vector3[] a) => Math.Sqrt(a.Zip(best, (p, q) => (double)Vector3.DistanceSquared(Vector3.Min(p, Vector3.One), Vector3.Min(q, Vector3.One))).Average());
        double before = Error(noisy);
        foreach (bool adapter in new[] { false, true })
        {
            var filter = new FilmDenoiser(adapter: adapter);
            foreach (bool guides in new[] { true, false })
            {
                tracer.CopyTo(noisy, albedo, normal);
                filter.Apply(noisy, albedo, normal, width, height, guides);
                Check(Error(noisy) < before * .6, $"The denoiser on {filter.Device} leaves {Error(noisy):F4} of {before:F4}");
            }
            filter.Apply(new Vector3[64], new Vector3[64], new Vector3[64], 8, 8);
            filter.Dispose();
            Throws<ObjectDisposedException>(() => filter.Apply(new Vector3[64], new Vector3[64], new Vector3[64], 8, 8), "A closed denoiser refuses work");
        }
        using (var filter = new FilmDenoiser())
        {
            string device = filter.Device;
            Console.WriteLine($"  the denoiser uses {device}");
            if (device != "CPU")
            {
                // A buffer that is too small stands for an adapter without memory.
                tracer.CopyTo(noisy, albedo, normal);
                filter.Apply(noisy, albedo, normal, width, height);
                const System.Reflection.BindingFlags hidden = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
                object Get(string name) => typeof(FilmDenoiser).GetField(name, hidden)!.GetValue(filter)!;
                var small = ((Delegate)Get("_newBuffer")).DynamicInvoke(Get("_device"), (nuint)12);
                ((Delegate)Get("_releaseBuffer")).DynamicInvoke(Get("_color"));
                typeof(FilmDenoiser).GetField("_color", hidden)!.SetValue(filter, small);
                tracer.CopyTo(noisy, albedo, normal);
                filter.Apply(noisy, albedo, normal, width, height, true);
                Check(filter.Device == "CPU" && Error(noisy) < before * .6, $"The CPU takes over when {device} fails");
            }
        }
        using (var film = new FilmPathTracer(48, 32, (scene, seconds) => Pose(scene, (float)seconds)) { Samples = 16, Noise = 0, View = light => light * .25f })
        {
            film.Tracer.Camera = PathCamera.Look(new(0, 1, 6), new(0, .6f, 0), .6f);
            film.Tracer.Lights = [new(new(-3, 4, 3), default, 2, 2, Vector3.One, 400)];
            var target = new UiOffscreenSurface(48, 32);
            int[] Frame(int samples, bool denoise)
            {
                (film.Samples, film.Denoise) = (samples, denoise);
                film.Draw(target, .1, .1);
                return [.. target.RgbaPixels.ToArray().Where((_, i) => i % 4 == 1).Select(g => (int)g)];
            }
            var clean = Frame(1024, false);
            double Off(int[] frame) => frame.Zip(clean, (a, b) => Math.Abs(a - b)).Average();
            double raw = Off(Frame(16, false)), cleaned = Off(Frame(16, true));
            Check(cleaned < raw * .7, $"A film frame is denoised: {cleaned:F2} instead of {raw:F2}");
        }
        Throws<InvalidOperationException>(() => new FilmDenoiser("missing.dll"), "The denoiser needs an existing file");
    }
}
