using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Reflection.Metadata;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

[assembly: MetadataUpdateHandler(typeof(Duxel.Game.Gpu))]

namespace Duxel.Game;

/// <summary>Where the loops of <see cref="Gpu"/> run.</summary>
public enum GpuMode
{
    /// <summary>On the graphics adapter when it can, otherwise on the CPU.</summary>
    Automatic,
    /// <summary>Always on the CPU.</summary>
    Cpu,
    /// <summary>On the graphics adapter. A loop that cannot run there throws and says why.</summary>
    Adapter
}

/// <summary>What is known about one loop body.</summary>
public sealed class GpuLoop
{
    internal GpuLoop(string name, bool flat) => (Name, IsFlat) = (name, flat);
    internal bool IsFlat { get; }

    /// <summary>The method that contains the loop.</summary>
    public string Name { get; }
    /// <summary>Why the loop runs on the CPU. Null when the graphics adapter runs it.</summary>
    public string? Reason { get; internal set; }
    /// <summary>How often the graphics adapter ran the loop.</summary>
    public int Runs { get; internal set; }
    /// <summary>The time of all runs together on the graphics adapter.</summary>
    public double Milliseconds { get; internal set; }
}

/// <summary>Run the body of a loop on the graphics adapter. The body is ordinary C#: it may call methods, use captured numbers,
/// vectors, structures and arrays, and writes its results to a <see cref="GpuArray{T}"/>. Elements run in no fixed order. Without a
/// suitable adapter, or when the body uses something that shaders do not have, the same code runs on all CPU cores.</summary>
public static unsafe class Gpu
{
    internal static readonly Lock Gate = new();
    /// <summary>Programs by loop body. Scripts that are unloaded take theirs with them.</summary>
    private static readonly ConditionalWeakTable<Module, Dictionary<MethodInfo, Loops>> Programs = [];
    private static readonly List<WeakReference<GpuLoop>> Reports = [];
    private static GpuDevice? _device;
    private static KernelCall? _call;
    private static string _reason = "";
    private static bool _tried, _wasReset;

    private sealed class Loops(GpuLoop report)
    {
        public readonly List<KernelProgram> Variants = [];
        public readonly GpuLoop Report = report;
        /// <summary>The adapter that the variants were made for.</summary>
        public GpuDevice? Device;
        /// <summary>The loop uses something that shaders do not have.</summary>
        public bool IsRefused;
        /// <summary>The adapter had too little memory. The time when it is worth another try.</summary>
        public long Later;
        /// <summary>Classes whose static constructor has run.</summary>
        public readonly HashSet<Type> Ready = [];
    }

    public static GpuMode Mode { get; set; } = Environment.GetEnvironmentVariable("DUXEL_GPU") switch
    {
        "off" => GpuMode.Cpu,
        "on" => GpuMode.Adapter,
        _ => GpuMode.Automatic
    };

    /// <summary>Loops can run on a graphics adapter. The first call opens it.</summary>
    public static bool IsAvailable => Mode != GpuMode.Cpu && Device() != null;

    /// <summary>The selected mode and adapter allow hardware ray queries. A particular
    /// loop may still fall back to the CPU in automatic mode.</summary>
    public static bool SupportsRayQueries => Mode != GpuMode.Cpu && Device() is { Rays: true };

    /// <summary>The name of the graphics adapter, or why there is none.</summary>
    public static string Adapter => Device()?.Name ?? _reason;

    /// <summary>True inside a loop that runs on the graphics adapter. The CPU sees false, so a body can choose between two ways.</summary>
    public static bool IsRunning => false;

    /// <summary>All loops so far with their time on the graphics adapter, or the reason why they run on the CPU. Without an adapter the
    /// list stays empty, and <see cref="Adapter"/> says why there is none.</summary>
    public static IReadOnlyList<GpuLoop> Report
    {
        get
        {
            lock (Gate)
            {
                if (_device is { Failed: false }) _device.Finish();
                Reports.RemoveAll(r => !r.TryGetTarget(out _));
                return [.. Reports.Select(r => r.TryGetTarget(out var loop) ? loop : null!)];
            }
        }
    }

    internal static GpuDevice? Device()
    {
        lock (Gate)
        {
            if (_device is { Failed: true })
            {
                _device.Dispose();
                // Programs and arrays notice that the adapter is a new one. One reset may have any cause. After a second one the
                // loops stay on the CPU, because Windows stops completely after a few more.
                (_device, _call, _collect, _collectCall) = (null, null, null, null);
                _reason = "The graphics adapter stopped responding twice.";
                (_tried, _wasReset) = (_wasReset, true);
            }
            if (_tried) return _device;
            _tried = true;
            // Shaders are made from the instructions of the program, which compiled programs no longer have.
            if (!RuntimeFeature.IsDynamicCodeSupported) _reason = "The program was compiled ahead of time.";
            else if (OperatingSystem.IsBrowser()) _reason = "The browser version runs loops on the CPU.";
            else _device = GpuDevice.TryOpen(out _reason);
            if (_device != null) _call = new(_device);
            return _device;
        }
    }

    /// <summary>Hot reload changed the code of the program.</summary>
    internal static void ClearCache(Type[]? types)
    {
        lock (Gate) Programs.Clear();
    }

    /// <summary>Call the body for every index from 0 to count - 1.</summary>
    public static void For(int count, Action<int> body)
    {
        ArgumentNullException.ThrowIfNull(body);
        if (count <= 0 || TryRun(body, true, 0, 0, count, 1)) return;
        Parallel.For(0, count, body);
    }

    /// <summary>Call the body for every column and row.</summary>
    public static void For(int width, int height, Action<int, int> body) => For(0, 0, width, height, body);

    /// <summary>Call the body for every column from left to right - 1 and every row from top to bottom - 1.</summary>
    public static void For(int left, int top, int right, int bottom, Action<int, int> body)
    {
        ArgumentNullException.ThrowIfNull(body);
        if (left < 0 || top < 0) throw new ArgumentOutOfRangeException(left < 0 ? nameof(left) : nameof(top));
        if (right <= left || bottom <= top || TryRun(body, false, left, top, right, bottom)) return;
        Parallel.For(top, bottom, y =>
        {
            for (int x = left; x < right; x++) body(x, y);
        });
    }

    /// <summary>Add to an element that other elements of the same loop may add to at the same time. The parts are rounded to 1/262144,
    /// so the sum does not depend on the order. A sum stays below 8,192. The element must not be read in the same loop.</summary>
    public static void Add<T>(GpuArray<T> target, int index, T value) where T : unmanaged
    {
        if ((uint)index >= (uint)target.Length) throw new IndexOutOfRangeException();
        if (typeof(T) == typeof(int) || typeof(T) == typeof(uint)) Interlocked.Add(ref Unsafe.As<T, int>(ref target[index]), Unsafe.As<T, int>(ref value));
        else if (typeof(T) == typeof(float) || typeof(T) == typeof(System.Numerics.Vector2) || typeof(T) == typeof(System.Numerics.Vector3) || typeof(T) == typeof(System.Numerics.Vector4))
        {
            if (!target.Table.HasCpuSums) lock (Gate) target.MakeCpuSums();
            target.Table.AddOnCpu(index, MemoryMarshal.Cast<T, float>(new ReadOnlySpan<T>(ref value)));
        }
        else throw new NotSupportedException($"Gpu.Add cannot add {typeof(T).Name}.");
    }

    /// <summary>Keep the smaller of a number and an element that other elements of the same loop may change at the same time, such as
    /// the distance to the nearest surface. The result does not depend on the order. The element must not be read in the same loop.</summary>
    public static void Min(GpuArray<float> target, int index, float value) => Limit(ref target.Apart(index), value, false);
    /// <inheritdoc cref="Min(GpuArray{float}, int, float)"/>
    public static void Min(GpuArray<int> target, int index, int value) => Limit(ref target[index], value, false);
    /// <inheritdoc cref="Min(GpuArray{float}, int, float)"/>
    public static void Min(GpuArray<uint> target, int index, uint value) => Limit(ref target[index], value, false);

    /// <summary>Keep the larger of a number and an element that other elements of the same loop may change at the same time. The result
    /// does not depend on the order. The element must not be read in the same loop.</summary>
    public static void Max(GpuArray<float> target, int index, float value) => Limit(ref target.Apart(index), value, true);
    /// <inheritdoc cref="Max(GpuArray{float}, int, float)"/>
    public static void Max(GpuArray<int> target, int index, int value) => Limit(ref target[index], value, true);
    /// <inheritdoc cref="Max(GpuArray{float}, int, float)"/>
    public static void Max(GpuArray<uint> target, int index, uint value) => Limit(ref target[index], value, true);

    private static void Limit<T>(ref T place, T value, bool largest) where T : unmanaged, System.Numerics.IComparisonOperators<T, T, bool>
    {
        ref int word = ref Unsafe.As<T, int>(ref place);
        int now = Volatile.Read(ref word);
        while (largest ? value > Unsafe.BitCast<int, T>(now) : value < Unsafe.BitCast<int, T>(now))
        {
            int seen = Interlocked.CompareExchange(ref word, Unsafe.BitCast<T, int>(value), now);
            if (seen == now) return;
            now = seen;
        }
    }

    /// <summary>Wait until all loops are done. Errors inside a loop, such as an index outside an array, are thrown here or when a
    /// result is read.</summary>
    public static void Finish()
    {
        lock (Gate)
        {
            if (_device is { Failed: false }) _device.Finish();
            if (_device?.TakeMistake() is { } mistake) throw new InvalidOperationException(mistake);
        }
    }

    private static bool TryRun(Delegate body, bool flat, int left, int top, int right, int bottom)
    {
        if (Mode == GpuMode.Cpu) return false;
        // This lets a program that is compiled ahead of time leave the translator out.
        if (!RuntimeFeature.IsDynamicCodeSupported) return Mode == GpuMode.Adapter ? throw new PlatformNotSupportedException(Adapter) : false;
        var ready = new List<Type>();
        while (true)
        {
            try
            {
                return TryRun(body, flat, left, top, right, bottom, ready);
            }
            catch (KernelStatics missing)
            {
                RuntimeHelpers.RunClassConstructor(missing.Owner.TypeHandle);
                ready.Add(missing.Owner);
            }
        }
    }

    private static bool TryRun(Delegate body, bool flat, int left, int top, int right, int bottom, List<Type> ready)
    {
        lock (Gate)
        {
            if (Device() is not { } device) return Mode == GpuMode.Adapter ? throw new PlatformNotSupportedException(_reason) : false;
            if (!body.HasSingleTarget) return Mode == GpuMode.Adapter ? throw new NotSupportedException("A loop with several bodies runs on the CPU.") : false;
            var method = body.Method;
            var known = Programs.GetOrCreateValue(method.Module);
            if (!known.TryGetValue(method, out var loops))
            {
                known[method] = loops = new(new(KernelTranslator.Name(method), flat));
                Reports.Add(new(loops.Report));
            }
            loops.Ready.UnionWith(ready);
            if (loops.IsRefused || Mode == GpuMode.Automatic && Environment.TickCount64 < loops.Later) return Refuse(null);
            if (loops.Device != device)
            {
                loops.Variants.Clear();
                loops.Device = device;
            }
            var call = _call!;
            try
            {
                Start(device, Choose(device, loops, call, body, flat), call, left, top, right, bottom);
                loops.Report.Reason = null;
                return true;
            }
            catch (KernelException error)
            {
                // The captured values were too many, or the loop cannot run there at all.
                loops.Report.Reason = error.Message;
                return Refuse(error);
            }
            catch (GpuMemoryException error) when (!device.Failed)
            {
                loops.Report.Reason = "the graphics adapter has too little free memory";
                loops.Later = Environment.TickCount64 + 10_000;
                return Refuse(error);
            }
            finally
            {
                call.Clear();
                // The captured arrays give back their storage when they are collected.
                GC.KeepAlive(body);
            }

            bool Refuse(Exception? error) =>
                Mode == GpuMode.Adapter ? throw new NotSupportedException($"{loops.Report.Name}: {loops.Report.Reason}.", error) : false;
        }
    }

    /// <summary>The program for the kinds of objects that the loop has captured this time, ready to run.</summary>
    private static KernelProgram Choose(GpuDevice device, Loops loops, KernelCall call, Delegate body, bool flat)
    {
        foreach (var variant in loops.Variants) if (variant.Capture(call, body.Target)) return variant;
        KernelProgram program;
        try
        {
            program = new(device, body, flat, loops.Report, loops.Ready);
        }
        catch (KernelException)
        {
            loops.IsRefused = true;
            throw;
        }
        loops.Variants.Add(program);
        return program.Capture(call, body.Target) ? program : throw new KernelException("the captured values change while the loop starts");
    }

    private static void Start(GpuDevice device, KernelProgram program, KernelCall call, int left, int top, int right, int bottom)
    {
        var reads = new List<GpuDevice.Buffer>(call.Copies);
        var writes = new List<GpuDevice.Buffer>();
        // Whoever reads the sums later may find too little memory for this program.
        if (call.Tables.Values.Any(use => use.Summed)) PrepareCollect(device);
        foreach (var (table, use) in call.Tables)
        {
            table.Prepare(device, use.Read, use.Written, use.Summed);
            if (use.Written) writes.Add(table.Buffer);
            else if (use.Read) reads.Add(table.Buffer);
            if (use.Summed) writes.Add(table.Sums);
        }
        foreach (var (source, scene) in call.Scenes)
        {
            scene.Prepare(source);
            reads.Add(scene.Triangles);
            reads.Add(scene.Tree);
        }
        device.Order(CollectionsMarshal.AsSpan(reads), CollectionsMarshal.AsSpan(writes));
        var run = new GpuRun();
        foreach (var table in call.Tables.Keys) run.Use(table.Origin);
        foreach (var (table, use) in call.Tables) table.Change(run, use.Written, use.Summed);
        program.Run(device, call, run, left, top, right, bottom);
        if (call.Scenes.Count > 0) device.Trace([.. reads, .. writes]);
    }

    private static KernelProgram? _collect;
    private static KernelCall? _collectCall;

    [MemberNotNull(nameof(_collect), nameof(_collectCall))]
    private static void PrepareCollect(GpuDevice device)
    {
        _collectCall ??= new(device);
        if (_collect != null) return;
        using var values = new GpuArray<float>(0);
        using var sums = new GpuArray<int>(0);
        _collect = new(device, new SumLoop(values, sums).Run, true, new("Gpu.Add", true), []);
    }

    /// <summary>Add the sums of an array to its values and set them back to zero.</summary>
    internal static void Collect(GpuDevice device, GpuArray<float> values, GpuArray<int> sums)
    {
        if (!RuntimeFeature.IsDynamicCodeSupported) return;
        PrepareCollect(device);
        if (!_collect.Capture(_collectCall, new SumLoop(values, sums))) throw new InvalidOperationException("Sums cannot be collected.");
        device.Order([], [values.Table.Buffer, sums.Table.Buffer]);
        _collect.Run(device, _collectCall, null, 0, 0, values.Length, 1);
        _collectCall.Clear();
    }

    private sealed class SumLoop(GpuArray<float> values, GpuArray<int> sums)
    {
        private readonly GpuArray<float> _values = values;
        private readonly GpuArray<int> _sums = sums;

        public void Run(int i)
        {
            int sum = _sums[i];
            if (sum == 0) return;
            _values[i] += sum * (1 / GpuTable.SumScale);
            _sums[i] = 0;
        }
    }
}
