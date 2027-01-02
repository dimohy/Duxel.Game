using Duxel.Core;

internal static partial class Program
{
    private static int _passes;

    public static int Main(string[] args)
    {
        if (args is ["--pose-bench"])
        {
            PoseBenchmark();
            return 0;
        }
        if (args is ["--regions"])
        {
            RegionTests();
            Console.WriteLine($"PASS {_passes} region checks.");
            return 0;
        }
        if (args is ["--motion"])
        {
            MotionTests();
            Console.WriteLine($"PASS {_passes} motion checks.");
            return 0;
        }
        if (args is ["--live-clock"])
        {
            LiveClockTests();
            Console.WriteLine($"PASS {_passes} live clock checks.");
            return 0;
        }
        if (args is ["--audio-device"])
        {
            AudioDeviceTests();
            Console.WriteLine($"PASS {_passes} audio device checks.");
            return 0;
        }
        if (args is ["--compiled-scene"])
        {
            ScriptTests();
            Console.WriteLine($"PASS {_passes} compiled scene and script checks.");
            return 0;
        }
        if (args is ["--film-mp4", var folder] && OperatingSystem.IsWindowsVersionAtLeast(6, 2))
        {
            FilmMp4Tests(folder);
            Console.WriteLine($"PASS {_passes} MP4 checks.");
            return 0;
        }
        if (args is ["--film-surfaces"])
        {
            FilmTransportTests();
            Console.WriteLine($"PASS {_passes} film surface checks.");
            return 0;
        }
        if (args is ["--film-oidn"])
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DUXEL_OIDN")))
            {
                Console.WriteLine("SKIP OIDN. Set DUXEL_OIDN to the Open Image Denoise library.");
                return 0;
            }
            DenoiserTests();
            Console.WriteLine($"PASS {_passes} OIDN checks.");
            return 0;
        }
        if (args is ["--film-gpu"])
        {
            FilmGpuTests();
            Console.WriteLine($"PASS {_passes} GPU checks.");
            return 0;
        }
        if (args is ["--gpu-loops"])
        {
            GpuLoopTests();
            GpuAdapterTests();
            Console.WriteLine($"PASS {_passes} loop checks.");
            return 0;
        }
        if (args is ["--mesh-batch"])
        {
            MeshTests();
            Console.WriteLine($"PASS {_passes} mesh batch checks.");
            return 0;
        }
        if (args is ["--mesh-scenes"])
        {
            MeshSceneTests(1);
            MeshSceneTests(4);
            Console.WriteLine($"PASS {_passes} mesh scene checks.");
            return 0;
        }
        if (args is ["--film", var output, var font])
        {
            FilmTests();
            FilmTextTests(output, font);
            Console.WriteLine($"PASS {_passes} film checks.");
            return 0;
        }
        if (args is ["--updates", var root])
        {
            UpdateTests(Path.GetFullPath(root)).GetAwaiter().GetResult();
            Console.WriteLine($"Game update checks passed: {_passes}");
            return 0;
        }
        if (args is ["--studio-controls", var directory])
        {
            StudioControlTests(directory);
            return 0;
        }
        if (args is ["--ray-cost", "eager" or "deferred"])
        {
            MeasureRayTrees(args[1] == "deferred");
            return 0;
        }
        if (args is ["--film-cost", var destination])
        {
            MeasureFilm(destination);
            return 0;
        }
        if (args is ["--gpu-rays"])
        {
            MeshRayGpuTests();
            if (_passes > 0) Console.WriteLine($"PASS {_passes} ray checks.");
            return 0;
        }
        RuntimeTests();
        ScriptTests();
        GamepadTests();
        TouchTests();
        GraphicsTests();
        MeshTests();
        FilmTests();
        GpuLoopTests();
        VoxelTests();
        TerrainTests();
        MotionTests();
        RegionTests();
        CompositionTests();
        var motion = new Duxel.Game.RemoteMotion(12);
        motion.Receive(new(0, 0, 0), 1100, 0);
        motion.Receive(new(.5f, 0, 0), 1150, .05f);
        Check(motion.Advance(.05f).X > .5f && motion.Advance(1).X <= 1.701f,
            "Lead delayed movement and cap prediction on missing samples");
        Check(!motion.Receive(new(100, 0, 0), 1120, 0), "Ignore old motion samples");
        motion.Receive(new(1, 0, 0), 1200, .08f);
        Check(motion.Advance(.5f, (p, _) => p).X <= 1.001f, "Stop prediction at an obstacle");
        motion.Receive(new(80, 0, 0), 1250, .1f);
        Check(motion.Snapped && motion.Advance(.05f).X == 80, "Teleport without interpolating across the map");
        motion.Receive(new(80.1f, 0, 0), 1300, .1f, true);
        Check(motion.Velocity == default, "Sitting cancels extrapolation");
        var frames = new Duxel.Game.GameFrameHistory(100);
        frames.Record(double.NaN);
        frames.Record(0);
        Check(frames.Read().Count == 0, "Ignore missing presentation times");
        for (int i = 1; i <= 100; i++) frames.Record(i / 1000d);
        var perf = frames.Read();
        Check(perf is { Count: 100, P99Fps: 500, P95Milliseconds: 95, P99Milliseconds: 99 }
            && Math.Abs(perf.P95Fps - 1000d / 6) < .00001 && Math.Abs(perf.Fps - 100 / 5.05) < .00001, "FPS and interval percentiles use reciprocal rank order");
        frames.Record(.101);
        Check(frames.Read() is { Count: 100, P95Milliseconds: 96 } next && Math.Abs(next.P99Fps - 1000d / 3) < .00001, "Presentation history discards the oldest");
        frames.Reset();
        frames.Record(.02);
        Check(frames.Read() is { Count: 1, Fps: 50, P95Milliseconds: 20 }, "Reset frame history after pacing changes");
        GltfTests();
        MeshRayTests();
        PhysicsTests();
        ContentTests();
        GroveTests();
        MarbleTests();
        CityTests();
        WindpostTests();
        var dir = Directory.CreateTempSubdirectory("duxel-studio-");
        try
        {
            AudioTests(dir.FullName, args.Contains("--audio"));
            StudioTests(dir.FullName);
            StudioDialogTests(dir.FullName);
            ProjectEditorTests(dir.FullName);
            ProjectPollTests(dir.FullName);
        }
        finally { if (!dir.EnumerateFileSystemInfos().Any()) dir.Delete(); }
        if (args.Contains("--graphics"))
        {
            GpuAdapterTests();
            MeshGpuTests();
            MeshEffectTests(1);
            MeshEffectTests(4);
            MeshSceneTests(1);
            MeshSceneTests(4);
            StudioControlTests();
            MeshRayGpuTests();
        }
        Console.WriteLine($"PASS {_passes} game checks.");
        return 0;
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
        _passes++;
        Console.WriteLine("PASS " + message);
    }

    private static void Throws<T>(Action test, string message) where T : Exception
    {
        try { test(); }
        catch (T) { Check(true, message); return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}: {message}");
    }

    private static UiContext Context() =>
        new(new(1, 1, UiTextureFormat.Rgba8Unorm, [255, 255, 255, 255],
            new Dictionary<int, UiGlyphInfo>(), new Dictionary<uint, float>(), 16, 0, 0, -1), new(1), new(2));

    private sealed class Screen(Action<UiImmediateContext> draw) : UiScreen
    {
        public override void Render(UiImmediateContext ui) => draw(ui);
    }

    private static UiDrawData Draw(UiContext context, Action<UiImmediateContext> action)
    {
        var input = new UiInputState(new(400, 300), false, false, false, false, false, false, 0, 0, [], [], default, default);
        context.NewFrame(new(1f / 60, new(1280, 720), new(1, 1)), input, new(0, 0, 1280, 720), UiTextSettings.Default);
        context.Render(new Screen(action));
        return context.GetDrawData();
    }
}
