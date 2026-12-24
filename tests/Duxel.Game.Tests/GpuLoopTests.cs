using System.Diagnostics;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Duxel.Core;
using Duxel.Game;

internal static partial class Program
{
    private static readonly float[] LoopWeights = [1, 2, 4];
    private static double _loopTolerance;

    /// <summary>Loops on the CPU, which every computer runs.</summary>
    private static void GpuLoopTests()
    {
        var mode = Gpu.Mode;
        Gpu.Mode = GpuMode.Cpu;
        try
        {
            using var cells = new GpuArray<int>(12);
            Gpu.For(1, 1, 3, 4, (x, y) => cells[y * 3 + x] = 10 * y + x);
            Check(cells.Values.SequenceEqual([0, 0, 0, 0, 11, 12, 0, 21, 22, 0, 31, 32]), "A loop visits the columns and rows of a rectangle");
            Gpu.For(0, i => cells[i] = -1);
            Gpu.For(2, 2, 2, 9, (x, y) => cells[x] = -1);
            Check(cells[0] == 0 && cells[2] == 0, "Empty ranges call nothing");
            Throws<ArgumentOutOfRangeException>(() => Gpu.For(-1, 0, 2, 2, (x, y) => { }), "Reject a negative corner");
            using var sums = new GpuArray<Vector2>(2);
            sums[1] = new(1, -1);
            Gpu.For(1000, i => Gpu.Add(sums, i & 1, new Vector2(.5f, i / 128f)));
            Check(sums[0] == new Vector2(250, 249500 / 128f) && sums[1] == new Vector2(251, 250000 / 128f - 1), "Sums from many threads are complete");
            using var ends = new GpuArray<float>([5, -5, 0]);
            Gpu.For(1000, i =>
            {
                Gpu.Min(ends, 0, 500 - i);
                Gpu.Max(ends, 1, i);
                Gpu.Min(ends, 2, float.NaN);
            });
            Check(ends.Values.SequenceEqual([-499, 999, 0]), "Smallest and largest values from many threads");
            Gpu.For(100_000, i =>
            {
                Gpu.Add(ends, 0, .0625f);
                Gpu.Max(ends, 1, i);
            });
            Check(ends.Values.SequenceEqual([5751, 99_999, 0]), "Add to one element and compare another in the same loop");
            ends[0] = -499;
            ends[1] = 999;
            using var copy = new GpuArray<float>(3);
            ends.CopyTo(copy);
            copy.Span[0] = 7;
            Check(ends[0] == -499 && copy[0] == 7 && copy[1] == 999, "A copy has its own storage");
            copy.CopyFrom([1, 2, 3]);
            var read = new float[4];
            copy.CopyTo(read);
            Check(read.AsSpan().SequenceEqual([1, 2, 3, 0]), "Copy values in and out");
            copy.Clear();
            Check(copy.Values.SequenceEqual([0, 0, 0]), "Clear an array");
            Throws<ArgumentException>(() => copy.CopyFrom([1]), "Reject a source of another length");
            Throws<ArgumentException>(() => ends.CopyTo(new GpuArray<float>(2)), "Reject a target of another length");
            Throws<IndexOutOfRangeException>(() => Gpu.Add(ends, 3, 1f), "Reject a sum outside the array");
            Throws<ArgumentOutOfRangeException>(() => new GpuArray<int>(-1), "Reject a negative length");
            Throws<ArgumentOutOfRangeException>(() => new GpuArray<Vector4>(1 << 28), "Reject more than 2 GB");
            GC.Collect();
            GC.WaitForPendingFinalizers();
            copy.Dispose();
            Throws<ObjectDisposedException>(() => copy[0] = 1, "Reject changes after Dispose");
            Throws<ObjectDisposedException>(() => copy.CopyFrom([1, 2, 3]), "Reject new values after Dispose");
            int calls = 0;
            Action<int> twice = i => Interlocked.Increment(ref calls);
            Gpu.For(10, twice + twice);
            Check(calls == 20, "Several bodies run one after another");
            Check(!Gpu.IsAvailable && !Gpu.IsRunning, "The CPU can be chosen");
            PaperShadows("CPU");
        }
        finally { Gpu.Mode = mode; }
        CutoutReferenceTests();
    }

    /// <summary>The same loops on the graphics adapter. The CPU decides what is right.</summary>
    private static void GpuAdapterTests()
    {
        if (!Gpu.IsAvailable)
        {
            Console.WriteLine($"SKIP loops on the graphics adapter. {Gpu.Adapter}");
            return;
        }
        Console.WriteLine(Gpu.Adapter);
        var mode = Gpu.Mode;
        try
        {
            Gpu.Mode = GpuMode.Adapter;
            using (var probe = new GpuArray<float>([1.0001f, 0]))
            {
                Gpu.For(1, i => probe[1] = MathF.FusedMultiplyAdd(probe[0], probe[0], -1));
                // Some adapters round the product before they add. Then numbers agree up to the last digits.
                _loopTolerance = probe[1] == MathF.FusedMultiplyAdd(1.0001f, 1.0001f, -1) ? 0 : 1e-3;
                if (_loopTolerance > 0) Console.WriteLine($"This adapter rounds twice in a multiply-add. Differences up to {_loopTolerance} are accepted.");
            }
            bool doubles;
            using (var probe = new GpuArray<float>(1))
            {
                double small = 1e-12;
                Gpu.For(1, i => probe[0] = (float)(1 + small - 1));
                doubles = probe[0] != 0;
            }
            new GpuLoopCases(Same<int>, Same<float>, Same<Vector2>, Same<Vector3>, Same<Vector4>, Same<byte>, Same<uint>, Same<long>, Same<Half>)
                .All(_loopTolerance == 0, doubles);
            Gpu.Mode = GpuMode.Adapter;
            PaperShadows("adapter");
            LoopOrder();
            LoopErrors(doubles);
            LoopMistakes();
            LoopThreads();
            LoopStatics();
            LoopTimes();
            LoopReplaces();
            LoopLosses();
            LoopShortages();
        }
        finally { Gpu.Mode = mode; }
    }

    private static void Same<T>(string name, int length, Action<GpuArray<T>> run, double tolerance = 0) where T : unmanaged
    {
        using var adapter = new GpuArray<T>(length);
        using var cpu = new GpuArray<T>(length);
        // The second run starts from the values of the first one.
        Gpu.Mode = GpuMode.Adapter;
        run(adapter);
        run(adapter);
        var values = new T[length];
        adapter.CopyTo(values);
        Gpu.Mode = GpuMode.Cpu;
        run(cpu);
        run(cpu);
        var expected = cpu.Values;
        tolerance = Math.Max(tolerance, _loopTolerance);
        for (int i = 0; i < length; i++)
        {
            double off = Difference(values[i], expected[i]);
            if (off > tolerance) throw new InvalidOperationException($"{name}: element {i} is {values[i]} instead of {expected[i]}.");
        }
        Check(true, $"The adapter agrees with the CPU: {name}");

        static double Difference(T a, T b)
        {
            if (typeof(T) != typeof(float) && typeof(T) != typeof(Vector2) && typeof(T) != typeof(Vector3) && typeof(T) != typeof(Vector4))
                return a.Equals(b) ? 0 : double.MaxValue;
            var x = MemoryMarshal.Cast<T, float>(new ReadOnlySpan<T>(ref a));
            var y = MemoryMarshal.Cast<T, float>(new ReadOnlySpan<T>(ref b));
            double largest = 0;
            for (int i = 0; i < x.Length; i++)
            {
                if (x[i].Equals(y[i]) || x[i] == y[i]) continue;
                double off = Math.Abs((double)x[i] - y[i]) / Math.Max(1, Math.Max(Math.Abs((double)x[i]), Math.Abs((double)y[i])));
                largest = double.IsNaN(off) ? double.MaxValue : Math.Max(largest, off);
            }
            return largest;
        }
    }

    /// <summary>New values arrive between short loops that do not use them. Drivers order loops and copies in different ways.</summary>
    private static void LoopOrder()
    {
        string[] ways = ["CopyFrom", "Span", "CopyTo", "Clear"];
        foreach (int size in new[] { 60_000, 500_000 })
        {
            using var picture = new GpuArray<int>(size);
            using var result = new GpuArray<int>(size);
            using var even = new GpuArray<int>(size);
            using var odd = new GpuArray<int>(size);
            using var before = new GpuArray<int>(64);
            using var after = new GpuArray<int>(64);
            Gpu.For(size, i => even[i] = i & 255);
            Gpu.For(size, i => odd[i] = 1000 + (i & 255));
            var painted = new int[size];
            var values = new int[size];
            for (int way = 0; way < ways.Length; way++)
            {
                int wrong = 0;
                for (int round = 1; round <= 25; round++)
                {
                    int now = way == 2 ? round & 1 : round;
                    if (way == 3) Gpu.For(size, i => picture[i] = -1);
                    else for (int i = 0; i < size; i++) painted[i] = now * 1000 + (i & 255);
                    Gpu.For(64, i => before[i] = now);
                    if (way == 0) picture.CopyFrom(painted);
                    else if (way == 1) painted.CopyTo(picture.Span);
                    else if (way == 2) (now == 0 ? even : odd).CopyTo(picture);
                    else picture.Clear();
                    Gpu.For(64, i => after[i] = now);
                    Gpu.For(size, i => result[i] = picture[i] + after[i & 63] - now);
                    result.CopyTo(values);
                    if (!values.AsSpan().SequenceEqual(painted)) wrong++;
                }
                Array.Clear(painted);
                Check(wrong == 0, $"A loop sees all that was done before it: {ways[way]} with {size} elements ({wrong} of 25 rounds are wrong)");
            }
        }
    }

    private static void LoopErrors(bool doubles)
    {
        var few = new float[3];
        using var many = new GpuArray<float>(100);
        foreach (var (error, run) in GpuLoopCases.Broken())
        {
            Says<InvalidOperationException>(error, () =>
            {
                run(many);
                Gpu.Finish();
            }, "The adapter reports a mistake");
            Gpu.Mode = GpuMode.Cpu;
            Throws<AggregateException>(() => run(many), $"The CPU finds it too: {error}");
            Gpu.Mode = GpuMode.Adapter;
        }
        double longest = Gpu.Report.Where(l => l.Name == "GpuLoopCases.Broken").Max(l => l.Milliseconds);
        Check(longest < 100, $"Loops end soon after a mistake (at most {longest:0.0} ms)");
        Throws<InvalidOperationException>(() =>
        {
            Gpu.For(8, i => many[i] = few[i]);
            _ = many.Values.Length;
        }, "Reading the result reports an index outside an array");
        Gpu.For(8, i => many[i] = i);
        Check(many[7] == 7, "Loops go on after an error");
        using var kept = new GpuArray<float>(16);
        LoopTarget?[] targets = [new() { Values = many }, null];
        Says<InvalidOperationException>("object that is null", () =>
        {
            Gpu.For(16, i =>
            {
                if (kept[i] != 0) return;
                var target = targets[i % 2]!;
                target.Values[i] = target.Before.X + target.After.Y + 3;
            });
            Gpu.Finish();
        }, "The adapter reports a missing target");
        Check(kept.Values.IndexOfAnyExcept(0f) < 0 && many[2] == 5 && many[3] == 3, "A loop with a mistake leaves other arrays alone");

        using var expected = new GpuArray<float>(100);
        foreach (var (reason, run) in GpuLoopCases.Refused(doubles))
        {
            Says<NotSupportedException>(reason, () => run(many), "Say why a loop cannot run on the adapter");
            many.Clear();
            Gpu.Mode = GpuMode.Automatic;
            run(many);
            Gpu.Mode = GpuMode.Cpu;
            run(expected);
            Gpu.Mode = GpuMode.Adapter;
            Check(many.Values.SequenceEqual(expected.Values), $"The CPU runs a loop that {reason}");
        }
        Check(Gpu.Report.Any(l => l is { Name: "GpuLoopCases.Refused", Reason: "Console.WriteLine is not available inside the loop" }) &&
            Gpu.Report.Any(l => l.Reason == null && l.Runs > 0 && l.Milliseconds > 0), "The report has reasons and times");

        // Too much for the block of captured values, then little enough again.
        var rows = Enumerable.Range(0, 5000).Select(k => new float[] { k }).ToArray();
        Action<int> reads = i => many[i] = rows[i][0];
        Says<NotSupportedException>("too many captured values", () => Gpu.For(100, reads), "Refuse a list that is too long");
        rows = rows[..100];
        Gpu.For(100, reads);
        Check(many[99] == 99, "A shorter list runs on the adapter again");

        Action<int> one = i => many[i] = 1, two = i => many[i] += 2;
        Gpu.For(100, one);
        Gpu.For(100, two);
        Throws<NotSupportedException>(() => Gpu.For(100, one + two), "The adapter refuses several bodies");
        Gpu.Mode = GpuMode.Automatic;
        Gpu.For(100, one + two);
        Gpu.Mode = GpuMode.Adapter;
        Check(many[5] == 3, "The CPU runs several bodies");
        var gone = new GpuArray<float>(8);
        gone.Dispose();
        Throws<ObjectDisposedException>(() => Gpu.For(8, i => gone[i] = i), "A loop refuses an array after Dispose");
    }

    /// <summary>Who hears of which mistake.</summary>
    private static void LoopMistakes()
    {
        var few = new float[3];
        using var first = new GpuArray<float>(8);
        using var second = new GpuArray<float>(8);
        using var third = new GpuArray<float>(8);
        Gpu.For(8, i => first[i] = few[i] + 1);
        Gpu.For(8, i => second[i] = few[i] + 2);
        Check(Message(() => _ = first.Values.Length).Length > 0 && Message(() => _ = second.Values.Length).Length > 0, "Each loop reports its own mistake");
        Check(Message(Gpu.Finish).Length == 0 && Message(() => _ = second.Values.Length).Length == 0, "Nobody hears of it twice");
        Gpu.For(8, i => first[i] = few[i] + 1);
        Gpu.For(8, i => second[i] = few[i] + 2);
        Check(Message(Gpu.Finish).Length > 0 && Message(Gpu.Finish).Length > 0 && Message(Gpu.Finish).Length == 0, "Finish reports one mistake after another");

        // The next picture may use the same arrays.
        Gpu.For(8, i =>
        {
            first[i] = few[i] + 1;
            second[i] = i;
        });
        Check(Message(() => _ = first.Values.Length).Length > 0, "A loop with two results reports its mistake");
        Gpu.For(8, i =>
        {
            first[i] = few[i % 3] + 1;
            second[i] += 1;
        });
        Check(Message(() => _ = first.Values.Length).Length == 0 && Message(() => _ = second.Values.Length).Length == 0 && Message(Gpu.Finish).Length == 0, "The next loop on the same arrays is right again");

        // Threads that have worked together before
        Apart(() => Gpu.For(8, i => second[i] = i));
        Apart(() => Gpu.For(8, i => third[i] = second[i]));
        Apart(() => Gpu.For(8, i => first[i] = few[i] + 1));
        Apart(() => Gpu.For(8, i => second[i] = first[i] + 1));
        Apart(() => Gpu.For(8, i => third[i] = second[i] + 1));
        Check(Message(() => _ = third.Values.Length).Length > 0, "A mistake follows its values through three threads");

        // A thread of a pool changes its work.
        using var step = new Barrier(2);
        string late = "";
        var worker = new Thread(() =>
        {
            Gpu.For(8, i => first[i] = few[i] + 1);
            step.SignalAndWait();
            step.SignalAndWait();
            Gpu.For(8, i => third[i] = i);
            late = Message(() => _ = third.Values.Length);
        });
        worker.Start();
        step.SignalAndWait();
        bool heard = Message(() => _ = first.Values.Length).Length > 0;
        step.SignalAndWait();
        worker.Join();
        Check(heard && late.Length == 0, "A mistake that was reported does not turn up in other work of the same thread");
        Gpu.Mode = GpuMode.Cpu;
        Gpu.For(8, i => third[i] = first[i]);
        Gpu.Mode = GpuMode.Adapter;
        Check(third[7] == 1, "A loop on the CPU can use the values after that");
    }

    private static string Message(Action run)
    {
        try
        {
            run();
            return "";
        }
        catch (InvalidOperationException error)
        {
            return error.Message;
        }
    }

    /// <summary>Run something on another thread and wait for it.</summary>
    private static void Apart(Action run)
    {
        var other = new Thread(() => run());
        other.Start();
        other.Join();
    }

    /// <summary>The time in the report is the one that the adapter needs. NVIDIA's driver writes it down too early behind the last loop.</summary>
    private static void LoopTimes()
    {
        const int size = 65536;
        using var result = new GpuArray<float>(size);
        int turns = 50;
        float Slow(int i)
        {
            float a = i * 1e-6f;
            for (int k = 0; k < turns; k++) a = MathF.Sin(a) + .1f;
            return a;
        }
        Action<int> alone = i => result[i] = Slow(i), first = i => result[i] = Slow(i) + 1, brief = i => result[i] += 1, last = i => result[i] = Slow(i) + result[i];
        Gpu.For(size, alone);
        var loop = Gpu.Report[^1];
        while (Enumerable.Range(0, 3).Min(_ => Clock(() => Gpu.For(size, alone))) < 6) turns *= 2;
        double share = 0;
        for (int round = 0; round < 8; round++)
        {
            double before = loop.Milliseconds, clock = Clock(() => Gpu.For(size, alone));
            share = Math.Max(share, (loop.Milliseconds - before) / clock);
        }
        Check(share is > .4 and < 1.05, $"The report has the time of a loop that runs alone ({share:P0} of the clock)");

        Action<int>[] bodies = [first, brief, last];
        var loops = bodies.Select(body =>
        {
            Gpu.For(size, body);
            return Gpu.Report[^1];
        }).ToArray();
        double[] best = [0, 0, 0];
        for (int round = 0; round < 8; round++)
        {
            var before = loops.Select(one => one.Milliseconds).ToArray();
            double clock = Clock(() => Array.ForEach(bodies, body => Gpu.For(size, body)));
            var parts = loops.Select((one, i) => (one.Milliseconds - before[i]) / clock).ToArray();
            if (parts.Sum() > best.Sum()) best = parts;
        }
        Check(best.Sum() is > .4 and < 1.05 && best[0] > 3 * best[1] && best[2] > 3 * best[1], $"The report has the times of loops that follow each other ({string.Join(", ", best.Select(b => $"{b:P0}"))} of the clock)");

        static double Clock(Action run)
        {
            Gpu.Finish();
            long start = Stopwatch.GetTimestamp();
            run();
            Gpu.Finish();
            return Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }
    }

    private sealed class LoopWorld
    {
        public float[] Heights = [];
        public GpuArray<float> Colors = null!;
    }

    /// <summary>Another part of the program replaces arrays while a long loop is given to the adapter part after part.</summary>
    private static void LoopReplaces()
    {
        const int size = 1 << 20, few = 100_003;
        var world = new LoopWorld();
        using var result = new GpuArray<float>(size);
        Fill();
        var device = Hidden(typeof(Gpu), "_device").GetValue(null)!;
        int parts = 0, fewest = 2;
        Answer((right, step) =>
        {
            if (step != "start the work") return right;
            if (parts++ == 0) Fill();
            GC.Collect();
            GC.WaitForPendingFinalizers();
            fewest = Math.Min(fewest, Buffers());
            return right;
        });
        Gpu.For(size, i => result[i] = world.Heights[i % few] + world.Colors[i % few]);
        Fail(null, 0);
        bool right = true;
        for (int i = 0; i < size; i++) right &= result[i] == i % few * 3;
        Check(parts > 1 && fewest == 2 && right, $"Arrays that are replaced during a long loop stay until its last part ({fewest} of 2 during {parts} parts)");

        int Buffers() => ((System.Collections.IEnumerable)Hidden(device.GetType(), "_alive").GetValue(device)!).Cast<object>().Count(b => b.GetType().GetField("Size")?.GetValue(b) is few * 4L);

        [MethodImpl(MethodImplOptions.NoInlining)]
        void Fill()
        {
            world.Heights = [.. Enumerable.Range(0, few).Select(i => (float)i)];
            world.Colors = new(few);
            for (int i = 0; i < few; i++) world.Colors[i] = i * 2;
        }
    }

    /// <summary>The adapter has too little memory for a moment, or for a longer time.</summary>
    private static void LoopShortages()
    {
        using var few = new GpuArray<float>(3);
        foreach (string step in (string[])["record commands", "finish the work"])
        {
            int times = 2;
            Answer((right, now) => now == step && times-- > 0 ? -2 : right);
            Gpu.For(3, i => few[i] = i + 5);
            Gpu.Finish();
            Fail(null, 0);
            Check(times < 1 && few[2] == 7, $"Try again to {step}");
        }

        // After a reset, the adapter has reserved little memory for reading.
        const int size = 900_000;
        Fail("finish the work", -4);
        Throws<InvalidOperationException>(() =>
        {
            Gpu.For(3, i => few[i] = i);
            Gpu.Finish();
        }, "Report a reset before the shortage");
        Fail(null, 0);
        ForgetResets();
        using var numbers = new GpuArray<int>(size);
        using var sums = new GpuArray<float>(size);
        Gpu.For(size, i => numbers[i] = i);
        Gpu.For(size, i => Gpu.Add(sums, i, i & 1023));
        int tries = 0;
        Answer((right, step) =>
        {
            if (!step.StartsWith("reserve", StringComparison.Ordinal) && step is not ("load a shader" or "compile a shader")) return right;
            tries++;
            return -2;
        });
        Gpu.Mode = GpuMode.Automatic;
        Action<int> more = i => numbers[i] = numbers[i] * 2 + (int)sums[i];
        Gpu.For(size, more);
        bool isRight = tries > 0;
        for (int i = 0; i < size; i++) isRight &= numbers[i] == i * 2 + (i & 1023);
        Fail(null, 0);
        Check(isRight, "The CPU gets the values and the sums when there is no memory left for a new program");
        Gpu.Mode = GpuMode.Adapter;
        Gpu.For(size, more);
        Check(numbers[size - 1] == (size - 1) * 4 + 3 * (size - 1 & 1023), "The adapter runs the loop when there is memory again");
    }

    private static void Says<T>(string text, Action run, string name) where T : Exception
    {
        try
        {
            run();
        }
        catch (T error)
        {
            if (!error.Message.Contains(text, StringComparison.Ordinal)) throw new InvalidOperationException($"FAIL {name}: {text}. It says: {error.Message}");
            Check(true, $"{name}: {text}");
            return;
        }
        throw new InvalidOperationException($"FAIL {name}: {text}");
    }

    /// <summary>Let the driver answer the given step with an error from now on.</summary>
    private static void Fail(string? action, int result) =>
        Answer(action == null ? null : (right, step) => step.StartsWith(action, StringComparison.Ordinal) ? result : right);

    /// <summary>Change what the driver answers.</summary>
    private static void Answer(Func<int, string, int>? change) =>
        typeof(Gpu).Assembly.GetType("Duxel.Game.GpuDevice")!.GetProperty("Fault", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, change);

    /// <summary>A program stops using the adapter after two resets. Other tests need it again.</summary>
    private static void ForgetResets()
    {
        FieldInfo Field(string name) => typeof(Gpu).GetField(name, BindingFlags.Static | BindingFlags.NonPublic)!;
        Field("_wasReset").SetValue(null, false);
        if (Field("_device").GetValue(null) == null) Field("_tried").SetValue(null, false);
    }

    private static FieldInfo Hidden(Type type, string name) => type.GetField(name, BindingFlags.Static | BindingFlags.Instance | BindingFlags.NonPublic)!;

    /// <summary>The bytes in all buffers of an adapter.</summary>
    private static long BytesOf(object device) => ((System.Collections.IEnumerable)Hidden(device.GetType(), "_alive").GetValue(device)!).Cast<object>()
        .Sum(item => item.GetType().GetField("Size") is { } size ? (long)size.GetValue(item)! : 1);

    /// <summary>Too little memory and an adapter that was reset.</summary>
    private static void LoopLosses()
    {
        LoopMemory();
        const int size = 100_000;
        using var kept = new GpuArray<float>([1, 2, 3]);
        using var moved = new GpuArray<float>(3);
        using var large = new GpuArray<float>(size);
        Action<int> counts = i => large[i] = i;
        Fail("reserve", -2);
        Says<NotSupportedException>("too little free memory", () => Gpu.For(size, counts), "Refuse a loop without memory");
        Gpu.Mode = GpuMode.Automatic;
        Gpu.For(size, counts);
        Check(large[size - 1] == size - 1 && Gpu.Report.Any(l => l is { Name: "Program.LoopLosses", Reason: "the graphics adapter has too little free memory" }), "The CPU runs a loop without memory on the adapter");
        Fail(null, 0);
        Gpu.Mode = GpuMode.Adapter;
        Gpu.For(size, counts);
        Check(large[7] == 7 && Gpu.Report.All(l => l is not { Name: "Program.LoopLosses", Reason: not null }), "The adapter runs it again later");

        using var picture = new GpuArray<float>([4, 5, 6]);
        using var sums = new GpuArray<float>(3);
        for (int round = 0; round < 2; round++)
        {
            Gpu.For(3, i => Gpu.Add(sums, i, i));
            Gpu.For(3, i => moved[i] = kept[i] * 2 + picture[i]);
            var lost = Hidden(typeof(Gpu), "_device").GetValue(null)!;
            Fail("finish the work", -4);
            Says<InvalidOperationException>("stopped responding and was reset", () => _ = moved.Values.Length, "Report a reset");
            Fail(null, 0);
            Check(kept[2] == 3, "Values that the CPU knows survive a reset");
            picture.CopyTo(moved);
            Check(moved[1] == 5, "They can be copied to another array");
            Says<InvalidOperationException>("were lost", () => sums.CopyTo(moved), "Report lost sums");
            Check(moved[1] == 5, "The array for a copy that fails keeps its values");
            Says<InvalidOperationException>("were lost", () => _ = sums[0], "Report lost sums");
            sums.Clear();
            if (round == 1) break;
            Gpu.For(3, i => Gpu.Add(sums, i, i + 1));
            Check(sums.Values.SequenceEqual([1, 2, 3]), "Sums work again after a reset");
            Gpu.For(3, i => moved[i] = kept[i] * 2);
            Fail("finish the work", -4);
            Says<InvalidOperationException>("stopped responding and was reset", () => _ = moved.Values.Length, "Report another reset");
            Fail(null, 0);
            Hidden(typeof(Gpu), "_wasReset").SetValue(null, false);
            Throws<InvalidOperationException>(() => Gpu.For(3, i => large[i] = moved[i]), "Other values are lost");
            Throws<InvalidOperationException>(() => _ = moved[0], "Reading lost values fails");
            Check(moved.IsLost && !kept.IsLost, "Ask which values are lost");
            Gpu.For(3, i => moved[i] = kept[i] * 3);
            Check(moved[2] == 9 && !moved.IsLost, "The adapter works again after a reset");
            Check(BytesOf(lost) == 0, "The memory from before the reset is free");
            moved.Clear();
            Check(moved[2] == 0, "Clear an array after a reset");
        }
        Throws<PlatformNotSupportedException>(() => Gpu.For(3, i => moved[i] = 1), "No adapter after a second reset");
        Gpu.Mode = GpuMode.Automatic;
        moved.Clear();
        Gpu.For(3, i => moved[i] = kept[i] * 4);
        Check(moved[2] == 12 && !Gpu.IsAvailable && Gpu.Adapter.Contains("twice", StringComparison.Ordinal), "The CPU goes on after a second reset");
        ForgetResets();

        // Another thread hears of the reset.
        Gpu.Mode = GpuMode.Adapter;
        using var total = new GpuArray<int>(4);
        using var nearest = new GpuArray<float>(4);
        using var farthest = new GpuArray<int>(4);
        using var stage = new GpuArray<float>(4);
        Gpu.For(4, i =>
        {
            total[i] = farthest[i] = 5;
            nearest[i] = stage[i] = 5;
        });
        Gpu.Finish();
        Fail("finish the work", -4);
        Apart(() => Message(() =>
        {
            using var own = new GpuArray<int>(1);
            Gpu.For(1, i => own[i] = 1);
            Gpu.Finish();
        }));
        Fail(null, 0);
        ForgetResets();
        Says<InvalidOperationException>("were lost", () => Gpu.For(1, i => stage[1] = 7), "The first loop of a thread that changes lost values");
        Says<InvalidOperationException>("were lost", () => Gpu.For(4, i => Gpu.Add(total, i, 1)), "Nothing is added to a lost sum");
        Says<InvalidOperationException>("were lost", () => Gpu.For(4, i => Gpu.Min(nearest, i, 9)), "The smallest of lost values");
        Says<InvalidOperationException>("were lost", () => Gpu.For(4, i => Gpu.Max(farthest, i, 2)), "The largest of lost values");
        Check(total.IsLost && nearest.IsLost && farthest.IsLost && stage.IsLost, "The values are still lost");
        Gpu.For(4, i => stage[i] = i);
        Check(!stage.IsLost && stage[3] == 3, "The next loop fills the array again");
    }

    private static void LoopMemory()
    {
        // More than one block for values on their way to the adapter
        const int size = 5_000_000;
        var table = new float[size];
        using var result = new GpuArray<float>(3);
        using var large = new GpuArray<float>(size);
        using var copy = new GpuArray<float>(size);
        Action<int> reads = i => result[i] = table[i];
        Gpu.For(3, reads);
        Gpu.For(size, i => large[i] = i);
        large.CopyTo(table.AsSpan());
        table[0] = 1;
        Fail("reserve", -2);
        large.CopyTo(copy);
        Check(copy[size - 1] == size - 1, "The CPU copies an array when the adapter has no memory for the other one");
        Gpu.Mode = GpuMode.Automatic;
        Gpu.For(3, reads);
        Check(result[0] == 1, "The CPU reads a changed array when the adapter has no memory for it");
        Fail(null, 0);
        Gpu.Mode = GpuMode.Adapter;
        Gpu.For(3, reads);
        Check(result[0] == 1 && result[2] == 2, "The adapter gets the changed array later");

        // Values that no loop uses
        for (int round = 0; round < 40; round++) large.CopyFrom(table);
        long bytes = BytesOf(Hidden(typeof(Gpu), "_device").GetValue(null)!);
        Gpu.Finish();
        Check(bytes < 520 << 20, $"The memory for values on their way has a limit ({bytes >> 20} MB)");
    }

    private static class LoopTables
    {
        public static readonly GpuArray<float> Waves = Make(0);
        public static readonly float[] Steps = Waves.Values.ToArray();

        internal static GpuArray<float> Make(int wait)
        {
            var made = new GpuArray<float>(256);
            Thread.Sleep(wait);
            Gpu.For(256, i => made[i] = i * .5f);
            return made;
        }
    }

    private static class SharedLoopTables
    {
        public static readonly GpuArray<float> Waves = LoopTables.Make(200);
    }

    private static class SharedLoopNumber
    {
        public static readonly float Last = LoopTables.Make(200)[255];
    }

    private sealed class LoopTarget
    {
        public Vector4 Before = Vector4.One, After = Vector4.UnitY;
        public GpuArray<float> Values = null!;
    }

    /// <summary>Static fields whose values come from loops of their own.</summary>
    private static void LoopStatics()
    {
        using var result = new GpuArray<float>(256);
        for (int round = 0; round < 2; round++)
        {
            Gpu.For(256, i => result[i] = 1000 + LoopTables.Waves[i] + LoopTables.Steps[i]);
            Check(result[0] == 1000 && result[255] == 1255 && LoopTables.Waves[255] == 127.5f, "A loop starts the loops that make its tables");
        }
        // One thread makes the table while a loop of another one needs it.
        Both(() => _ = SharedLoopTables.Waves.Length, () => Gpu.For(256, i => result[i] = SharedLoopTables.Waves[i] + 1), "Two threads need the same table");
        Both(() => _ = SharedLoopNumber.Last, () => Gpu.For(256, i => result[i] = SharedLoopNumber.Last + 1), "Two threads need the same number");

        void Both(Action make, Action use, string name)
        {
            result.Clear();
            var loader = new Thread(() => make()) { IsBackground = true };
            var painter = new Thread(() =>
            {
                Thread.Sleep(50);
                use();
            }) { IsBackground = true };
            loader.Start();
            painter.Start();
            Check(loader.Join(20_000) && painter.Join(20_000) && result[255] == 128.5f, name);
        }
    }

    private static void LoopThreads()
    {
        // More loops than one batch holds, from several threads, with arrays that live for one round only.
        var totals = new double[4];
        Parallel.For(0, totals.Length, worker =>
        {
            for (int round = 0; round < 200; round++)
            {
                var line = new GpuArray<float>(64);
                int shift = worker * 1000 + round;
                Gpu.For(64, i => line[i] = i + shift);
                Gpu.For(64, i => line[i] *= LoopWeights[i % 3]);
                foreach (float value in line.Values) totals[worker] += value;
            }
        });
        bool right = true;
        for (int worker = 0; worker < totals.Length; worker++)
        {
            double total = 0;
            for (int round = 0; round < 200; round++)
                for (int i = 0; i < 64; i++) total += (i + worker * 1000 + round) * LoopWeights[i % 3];
            right &= total == totals[worker];
        }
        Check(right, "Threads share the adapter");

        // A mistake belongs to the thread that started the loop.
        var few = new float[3];
        using var wrong = new GpuArray<float>(8);
        using var fine = new GpuArray<float>(8);
        using var step = new Barrier(2);
        string first = "", second = "";
        var one = new Thread(() =>
        {
            Gpu.For(8, i => wrong[i] = few[i]);
            step.SignalAndWait();
            step.SignalAndWait();
            first = Message(() => _ = wrong.Values.Length);
        });
        var two = new Thread(() =>
        {
            Gpu.For(8, i => fine[i] = i);
            step.SignalAndWait();
            second = Message(() => _ = fine.Values.Length);
            step.SignalAndWait();
        });
        one.Start();
        two.Start();
        one.Join();
        two.Join();
        Check(first.Contains("outside an array", StringComparison.Ordinal) && second.Length == 0, "Only the thread with the mistake hears of it");
        var other = new Thread(() => Gpu.For(8, i => wrong[i] = few[i]));
        other.Start();
        other.Join();
        Check(Message(() => _ = fine.Values.Length).Length == 0 && Message(() => _ = wrong.Values.Length).Length > 0, "Whoever reads the result of a loop hears of its mistake");
        Check(Message(() => _ = wrong.Values.Length).Length == 0, "Only once");

        // The mistake reaches a picture that another thread makes from the wrong values, and still the thread that made it.
        string late = "";
        one = new Thread(() =>
        {
            Gpu.For(8, i => wrong[i] = few[i]);
            step.SignalAndWait();
            step.SignalAndWait();
            late = Message(() => _ = wrong.Values.Length);
        });
        one.Start();
        step.SignalAndWait();
        Gpu.For(8, i => fine[i] = wrong[i] + 1);
        Check(Message(() => _ = fine.Values.Length).Length > 0, "A mistake follows its values into the next loop");
        step.SignalAndWait();
        one.Join();
        Check(late.Length > 0, "The thread with the mistake hears of it even if another one did first");
    }

    private static UiOffscreenSurface PaperSheets(int seed, int width, int height)
    {
        var sheet = new UiOffscreenSurface(width, height);
        var canvas = new FilmCanvas(sheet);
        var random = new Random(seed);
        for (int i = 0; i < 40; i++)
        {
            var at = new Vector2(random.Next(-20, width + 20), random.Next(-20, height + 20));
            var contour = new Vector2[random.Next(3, 60)];
            for (int k = 0; k < contour.Length; k++)
            {
                var (s, c) = MathF.SinCos(k * MathF.Tau / contour.Length);
                contour[k] = at + new Vector2(c, s) * (5 + random.NextSingle() * width * .3f);
            }
            var color = new UiColor((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256), (byte)(i % 7 == 3 ? 120 : 255));
            canvas.Cutout(contour, color, i % 5 == 4 ? null : 1 - i / 40f, 1 + i % 5);
        }
        return sheet;
    }

    private static void PaperShadows(string side)
    {
        foreach (var (cast, opacity, radius, bias) in new[] { (new Vector2(9, 14), .47f, 3, .004f), (new Vector2(-21.4f, 3.7f), 1, 0, 0f), (new Vector2(0, -6), .2f, 8, .1f) })
        {
            var expected = PaperSheets(radius + 1, 211, 97);
            var actual = PaperSheets(radius + 1, 211, 97);
            new UiRelief().Shade(expected, cast, opacity, radius, bias: bias);
            var relief = new FilmRelief();
            relief.Shade(actual, cast, opacity, radius, bias);
            Check(actual.RgbaPixels.SequenceEqual(expected.RgbaPixels) && actual.Depth.SequenceEqual(expected.Depth), $"Paper shadows on the {side} with radius {radius}");
        }
        var sheet = PaperSheets(1, 40, 20);
        var before = sheet.RgbaPixels.ToArray();
        new FilmRelief().Shade(sheet, Vector2.Zero);
        new FilmRelief().Shade(sheet, Vector2.One, 0);
        Check(sheet.RgbaPixels.SequenceEqual(before), $"No shadow without an offset or strength on the {side}");
        Throws<ArgumentOutOfRangeException>(() => new FilmRelief().Shade(sheet, new(41, 0)), "Reject a cast beyond the picture");
        Throws<ArgumentOutOfRangeException>(() => new FilmRelief().Shade(sheet, Vector2.One, radius: 9), "Reject a wide filter");
        sheet.Depth[5] = float.NaN;
        Throws<ArgumentException>(() => new FilmRelief().Shade(sheet, Vector2.One), "Reject depth that is not a number");
    }

    /// <summary>FilmCanvas.Cutout skips edges that a sample line cannot meet and fills runs of equal coverage at once.
    /// The plain version below tests every edge and pixel.</summary>
    private static void CutoutReferenceTests()
    {
        var random = new Random(20);
        var plain = new UiOffscreenSurface(90, 60);
        var drawn = new UiOffscreenSurface(90, 60);
        var canvas = new FilmCanvas(drawn);
        for (int i = 0; i < 400; i++)
        {
            var contour = new Vector2[random.Next(3, 40)];
            for (int k = 0; k < contour.Length; k++) contour[k] = new(random.NextSingle() * 140 - 25, random.NextSingle() * 100 - 20);
            // Horizontal edges, vertical edges, whole coordinates and points on top of each other.
            if (i % 3 == 0) for (int k = 0; k < contour.Length; k++) contour[k] = new(MathF.Round(contour[k].X), MathF.Round(contour[k].Y));
            if (i % 4 == 1) contour[1] = contour[0];
            if (i % 5 == 2) contour[2].Y = contour[1].Y;
            canvas.Transform = i % 2 == 0 ? Matrix3x2.Identity : Matrix3x2.CreateRotation(i) * Matrix3x2.CreateScale(.7f, 1.2f) * Matrix3x2.CreateTranslation(40, 30);
            var color = new UiColor((byte)i, (byte)(i * 7), (byte)(i * 3), (byte)(i % 3 == 1 ? 90 : 255));
            float? depth = i % 6 == 5 ? null : i / 400f;
            int samples = i % 16 + 1;
            canvas.Cutout(contour, color, depth, samples);
            PlainCutout(plain, contour.Select(p => Vector2.Transform(p, canvas.Transform)).ToArray(), color, depth, samples);
            if (drawn.RgbaPixels.SequenceEqual(plain.RgbaPixels) && drawn.Depth.SequenceEqual(plain.Depth)) continue;
            throw new InvalidOperationException($"Cutout {i} differs from the plain version.");
        }
        Check(true, "400 random cutouts match the plain version in every pixel");
    }

    private static void PlainCutout(UiOffscreenSurface target, Vector2[] points, UiColor color, float? depth, int samples)
    {
        int width = target.Width;
        float top = Math.Min(target.Height, points.Min(p => p.Y)), bottom = Math.Max(0, points.Max(p => p.Y));
        if (Math.Min(width, points.Min(p => p.X)) >= Math.Max(0, points.Max(p => p.X)) || top >= bottom) return;
        int end = (int)MathF.Ceiling(Math.Min(target.Height, bottom));
        var changes = new float[width + 1];
        for (int y = (int)Math.Max(0, top); y < end; y++)
        {
            Array.Clear(changes);
            float lo = Math.Max(y, top), hi = Math.Min(y + 1, bottom), step = (hi - lo) / samples;
            for (int s = 0; s < samples; s++)
            {
                float scan = lo + (s + .5f) * step;
                var crossings = new List<float>();
                for (int i = 0; i < points.Length; i++)
                {
                    var a = points[(i + points.Length - 1) % points.Length];
                    var b = points[i];
                    if (a.Y > scan == b.Y > scan) continue;
                    double t = ((double)scan - a.Y) / ((double)b.Y - a.Y);
                    crossings.Add((float)(a.X + t * ((double)b.X - a.X)));
                }
                crossings.Sort();
                for (int i = 0; i + 1 < crossings.Count; i += 2)
                {
                    float left = Math.Max(0, crossings[i]), right = Math.Min(width, crossings[i + 1]);
                    if (left >= right) continue;
                    Change(left, step);
                    Change(right, -step);
                }
            }
            float coverage = 0;
            for (int x = 0; x < width; x++)
            {
                coverage += changes[x];
                if (coverage <= 0) continue;
                int at = y * width + x;
                if (depth is { } z && coverage >= .5f) target.Depth[at] = z;
                Blend(ref target.Colors[at], color, coverage >= .99999f && color.Rgba >> 24 == 255 ? 1 : Math.Min(1, coverage));
            }

            void Change(float edge, float weight)
            {
                int x = (int)edge;
                float part = edge - x;
                changes[x] += weight * (1 - part);
                if (part > 0) changes[x + 1] += weight * part;
            }
        }

        static void Blend(ref UiColor pixel, UiColor ink, float coverage)
        {
            uint f = ink.Rgba, b = pixel.Rgba;
            int a = (int)((f >> 24) * coverage + .5f);
            if (a <= 0) return;
            if (a >= 255)
            {
                pixel = ink;
                return;
            }
            if (b >> 24 != 255)
            {
                float alpha = a / 255f, behind = (1 - alpha) * (b >> 24) / 255;
                var mixed = (UiOffscreenSurface.Unpack(ink) * alpha + UiOffscreenSurface.Unpack(pixel) * behind) / (alpha + behind);
                mixed.W = alpha + behind;
                pixel = UiOffscreenSurface.Pack(mixed);
                return;
            }
            uint w = (uint)(a + (a >> 7)), v = 256 - w;
            uint redBlue = ((f & 0xff00ff) * w + (b & 0xff00ff) * v + 0x800080 >> 8) & 0xff00ff;
            uint green = ((f & 0xff00) * w + (b & 0xff00) * v + 0x8000 >> 8) & 0xff00;
            pixel = new(0xff000000 | redBlue | green);
        }
    }
}
