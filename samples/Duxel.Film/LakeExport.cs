using System.Diagnostics;
using Duxel.App;
using Duxel.Core;
using Duxel.Game;

internal static class LakeExport
{
    /// <summary>Draw the same frames on the graphics adapter and on the CPU, and show how far they differ.</summary>
    public static int Compare(string directory, LakeLight light)
    {
        const int count = 8;
        Directory.CreateDirectory(directory);
        var scene = new LakeScene(light);
        var process = Process.GetCurrentProcess();
        var pictures = new UiImageData[2][];
        for (int side = 0; side < 2; side++)
        {
            Gpu.Mode = side == 0 ? GpuMode.Automatic : GpuMode.Cpu;
            string name = Gpu.IsAvailable ? Gpu.Adapter : "CPU";
            // The first frame also prepares the loops.
            scene.DrawDistance(0);
            pictures[side] = new UiImageData[count];
            process.Refresh();
            var used = process.TotalProcessorTime;
            var clock = Stopwatch.StartNew();
            for (int i = 0; i < count; i++)
            {
                scene.DrawDistance((float)i / count);
                pictures[side][i] = scene.Master.Snapshot();
            }
            double milliseconds = clock.Elapsed.TotalMilliseconds / count;
            process.Refresh();
            Console.WriteLine($"{name}: {milliseconds:F1} ms per picture, {(process.TotalProcessorTime - used).TotalMilliseconds / count:F1} ms of CPU time");
            DuxelFrameCapture.SavePng(Path.Combine(directory, side == 0 ? "adapter.png" : "cpu.png"), pictures[side][0]);
        }
        int largest = 0;
        long different = 0, total = 0;
        for (int i = 0; i < count; i++)
        {
            var a = pictures[0][i].RgbaPixels;
            var b = pictures[1][i].RgbaPixels;
            total += a.Length;
            for (int k = 0; k < a.Length; k++)
            {
                int off = Math.Abs(a[k] - b[k]);
                largest = Math.Max(largest, off);
                if (off > 0) different++;
            }
        }
        Console.WriteLine($"{different} of {total} color values differ, by {largest} of 255 at most");
        foreach (var loop in Gpu.Report)
            Console.WriteLine(loop.Reason is { } reason ? $"{loop.Name}: on the CPU, {reason}" : $"{loop.Name}: {loop.Milliseconds / loop.Runs:F2} ms on the adapter");
        return 0;
    }

    public static int Run(string[] args)
    {
        bool preview = args[0] == "loop-preview";
        bool master = !preview && args.Contains("--master");
        string[] selection = args.Skip(2).Where(x => x != "--master").ToArray();
        if (selection.Length > 1 || preview && args.Contains("--master"))
            throw new ArgumentException("Select one lake or all lakes. --master is only available for loop.");
        LakeLight[] scenes = selection.Length == 0 ? Enum.GetValues<LakeLight>() :
            [Enum.Parse<LakeLight>(selection[0], ignoreCase: true)];
        string directory = Path.GetFullPath(args[1]);
        Directory.CreateDirectory(directory);
        var format = new FilmFormat(1536, 864, LakeScene.Fps, LakeScene.Frames + 1);
        // These slow pans are sensitive to refreshes of the encoder's prediction history.
        // Independent pictures cost more space but keep the loop seam as quiet as the surrounding frames.
        var options = new FilmMp4Options(IncludeAudio: false) { Quality = 70, KeyFrameInterval = 1 };
        if (!preview)
        {
            if (!OperatingSystem.IsWindowsVersionAtLeast(6, 2))
                throw new PlatformNotSupportedException("Use loop-preview on this host. MP4 export requires Windows Media Foundation.");
            FilmMp4.CheckSupport(directory, format, options);
        }
        foreach (var light in scenes)
        {
            var scene = new LakeScene(light);
            string FileName(string suffix) => Path.Combine(directory, light.ToString().ToLowerInvariant() + suffix);
            int ticks = 0;
            var simulation = new FilmSimulation(() => ticks = 0, tick =>
            {
                if (tick.Index != ticks++) throw new InvalidOperationException("Skipped simulation tick.");
            });
            var film = new Film(format, [new("lake", 0, format.Duration)],
                new Dictionary<string, FilmDraw> { ["lake"] = scene.Draw }, simulation: simulation);
            // Frame 480 is a check only. It never goes into the file.
            var first = film.Preview(0);
            var original = scene.Master.Snapshot();
            if (!film.Preview(LakeScene.Frames).RgbaPixels.AsSpan().SequenceEqual(first.RgbaPixels) ||
                !scene.Master.RgbaPixels.SequenceEqual(original.RgbaPixels))
                throw new InvalidOperationException("Loop phase drift.");
            DuxelFrameCapture.SavePng(FileName(".png"), original);
            if (preview)
            {
                film.Preview(120);
                DuxelFrameCapture.SavePng(FileName("-5s.png"), scene.Master.Snapshot());
                continue;
            }
            if (!OperatingSystem.IsWindowsVersionAtLeast(6, 2)) throw new PlatformNotSupportedException();
            using var raw = master ? new FileStream(FileName(".rgba"), FileMode.CreateNew, FileAccess.Write) : null;
            using var times = new StreamWriter(new FileStream(FileName(".csv"), FileMode.CreateNew, FileAccess.Write, FileShare.Read));
            times.WriteLine("frame,tick,timestamp,duration");
            int index = 0;
            var stopwatch = Stopwatch.StartNew();
            film.SaveMp4(FileName(".mp4"), 0, LakeScene.Frames, options, frame =>
            {
                if (index != frame.Time.Index || ticks != index * 5 || frame.Time.Tick != ticks)
                    throw new InvalidDataException("Frame and tick mismatch.");
                if (index == 0 && !scene.Master.RgbaPixels.SequenceEqual(original.RgbaPixels))
                    throw new InvalidDataException("The first frame changed during export.");
                raw?.Write(scene.Master.RgbaPixels);
                times.WriteLine($"{index},{ticks},{frame.Time.Timestamp},{frame.Time.Duration}");
                if (++index % 24 == 0)
                {
                    times.Flush();
                    Console.WriteLine($"{light} {index}/{LakeScene.Frames}  {stopwatch.Elapsed}");
                }
            });
            if (index != LakeScene.Frames || ticks != LakeScene.Frames * 5)
                throw new InvalidOperationException("Incomplete loop.");
        }
        return 0;
    }
}
