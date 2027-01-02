using System.Diagnostics;
using System.Numerics;
using System.Security.Cryptography;
using Duxel.App;
using Duxel.Core;
using Duxel.Game;
using Duxel.Game.Content;
using Duxel.Platform.Linux;
using Duxel.Platform.Windows;

internal static partial class Program
{
    // Keep timing separate from regression checks. No wall-time threshold is portable.
    private static void MeasureRayTrees(bool deferredFirst)
    {
        const int side = 256, count = 4096;
        Gpu.Mode = GpuMode.Adapter;
        Console.WriteLine(Gpu.Adapter);
        var vertices = new UiMeshVertex[(side + 1) * (side + 1)];
        var indices = new uint[side * side * 6];
        int n = 0;
        for (int y = 0; y <= side; y++)
        for (int x = 0; x <= side; x++)
        {
            uint v = (uint)(y * (side + 1) + x);
            vertices[v] = new(new(x, y, 0), Vector3.UnitZ, default, default);
            if (x == side || y == side) continue;
            indices[n++] = v; indices[n++] = v + 1; indices[n++] = v + side + 1;
            indices[n++] = v + 1; indices[n++] = v + side + 2; indices[n++] = v + side + 1;
        }
        var mesh = new UiMeshGeometry(vertices, indices);
        var immediate = new MeshRayScene();
        var deferred = new MeshRayScene();
        using var blocked = new GpuArray<int>(count);
        var scene = new MeshRayScene();
        static Ray3D Ray(int i) => new(new(i % 64 * 8 + .25f, i / 64 * 4 + .5f, 4), -Vector3.UnitZ);
        Action<int> query = i => blocked[i] = scene.Occluded(Ray(i), 0, 6) ? 1 : 0;
        Submit(scene, false, 0);
        _ = ReadCpu(scene);
        double[] early = new double[30], late = new double[30];
        for (int frame = -6; frame < early.Length; frame++)
        for (int pass = 0; pass < 2; pass++)
        {
            bool delay = ((frame + pass) % 2 == 0) == deferredFirst;
            scene = delay ? deferred : immediate;
            long start = Stopwatch.GetTimestamp();
            Submit(scene, delay, frame);
            Gpu.For(count, query);
            var answers = blocked.Values;
            double elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            for (int i = 0; i < answers.Length; i++)
                if (answers[i] != (i % 64 < 32 ? 1 : 0)) throw new InvalidDataException($"GPU ray {i} at {frame}.");
            if (frame >= 0) (delay ? late : early)[frame] = elapsed;
        }
        int runs = Gpu.Report.Sum(r => r.Runs);
        if (runs < 72) throw new InvalidOperationException($"Only {runs} GPU dispatches.");
        Gpu.Mode = GpuMode.Cpu;
        Print("eager", early, ReadCpu(immediate));
        Print("deferred", late, ReadCpu(deferred));
        Console.WriteLine($"PASS {runs} dispatches, {2 * early.Length * count} measured GPU and {2 * count} CPU queries.");

        void Submit(MeshRayScene target, bool delay, int frame)
        {
            target.Begin();
            target.Add(0, mesh, Matrix4x4.CreateTranslation(0, 0, .01f * frame));
            target.End(rebuild: false, deferCpuTree: delay);
        }

        static (double First, double Total) ReadCpu(MeshRayScene target)
        {
            long start = Stopwatch.GetTimestamp();
            if (!target.Occluded(Ray(0), 0, 6)) throw new InvalidDataException("First CPU ray.");
            double first = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            for (int i = 1; i < count; i++)
                if (target.Occluded(Ray(i), 0, 6) != (i % 64 < 32)) throw new InvalidDataException($"CPU ray {i}.");
            return (first, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        }

        static void Print(string label, double[] times, (double First, double Total) cpu)
        {
            Array.Sort(times);
            Console.WriteLine(FormattableString.Invariant($"{label} median={(times[14] + times[15]) / 2:F3} p95={times[28]:F3} first={cpu.First:F3} cpu={cpu.Total:F3} ms"));
        }
    }

    private static void MeasureFilm(string directory)
    {
        if (!File.Exists(Environment.GetEnvironmentVariable("DUXEL_OIDN")))
            throw new InvalidOperationException("Set DUXEL_OIDN to the denoiser library.");
        Gpu.Mode = GpuMode.Adapter;
        Console.WriteLine(Gpu.Adapter);
        using var linux = OperatingSystem.IsLinux() ? new LinuxPlatformTextBackend() : null;
        IPlatformTextBackend text = linux == null ? WindowsPlatformTextBackend.Instance : linux;
        var rig = new FilmLightRig([new("AREA", [-1, 3, 1], [.35f, -.42f, -.74f], [1, .75f, .55f], 24, 1.4f)],
            AreaSamples: 3, FilterWidth: 1.5f)
        {
            TraceShadows = true, IndirectSamples = 2, Environment = [.05f, .1f, .22f],
            PixelFilter = "blackmanHarris", Denoise = true
        };
        var scene = new FilmScene("Actor", 0, 8) { Model = "Wayfarer.glb", Camera = 0, Supersample = 2, Lighting = rig, Shadows = 1 };
        var document = new FilmDocument(144, 256, 30, 8, [scene]);
        using var process = Process.GetCurrentProcess();
        for (int attempt = 0; attempt <= 3; ++attempt)
        {
            string output = Path.Join(directory, attempt.ToString());
            if (Directory.Exists(output)) throw new IOException("Use a new output directory.");
            Directory.CreateDirectory(output);
            int before = Gpu.Report.Sum(loop => loop.Runs);
            TimeSpan cpu = process.TotalProcessorTime;
            long start = Stopwatch.GetTimestamp();
            var film = new FilmProject(AppContext.BaseDirectory, text).Create(document);
            double setup = Stopwatch.GetElapsedTime(start).TotalMilliseconds, save = 0;
            film.Render(0, document.Frames, frame =>
            {
                long clock = Stopwatch.GetTimestamp();
                DuxelFrameCapture.SavePng(Path.Join(output, $"{frame.Time.Index}.png"), frame.Image.Snapshot());
                save += Stopwatch.GetElapsedTime(clock).TotalMilliseconds;
            });
            double elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            double busy = (process.TotalProcessorTime - cpu).TotalMilliseconds;
            int runs = Gpu.Report.Sum(loop => loop.Runs) - before;
            if (runs <= 0) throw new InvalidOperationException("No lighting ran on the GPU.");
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            for (int i = 0; i < document.Frames; i++) hash.AppendData(File.ReadAllBytes(Path.Join(output, $"{i}.png")));
            Console.WriteLine(FormattableString.Invariant($"film={attempt} setup={setup:F2} save={save:F2} total={elapsed:F2} cpu={busy:F2} runs={runs} png={Convert.ToHexString(hash.GetHashAndReset())}"));
        }
    }
}
