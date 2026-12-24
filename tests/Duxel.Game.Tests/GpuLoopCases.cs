using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Duxel.Game;

/// <summary>Loop bodies that must give the same numbers on the graphics adapter and on the CPU. Each one uses another part of C#.</summary>
internal sealed class GpuLoopCases(GpuLoopCases.Run<int> ints, GpuLoopCases.Run<float> floats, GpuLoopCases.Run<Vector2> twos,
    GpuLoopCases.Run<Vector3> threes, GpuLoopCases.Run<Vector4> fours, GpuLoopCases.Run<byte> bytes, GpuLoopCases.Run<uint> uints,
    GpuLoopCases.Run<long> longs, GpuLoopCases.Run<Half> halves)
{
    /// <summary>Compare a loop on both sides. The tolerance is relative to the larger value, for functions such as Sin that adapters round differently.</summary>
    internal delegate void Run<T>(string name, int length, Action<GpuArray<T>> run, double tolerance = 0) where T : unmanaged;

    private const int N = 20000;
    private static readonly float[] Table = [.. Enumerable.Range(0, 97).Select(i => MathF.Sin(i * .37f))];
    private readonly Vector3 _tint = new(.3f, .6f, .9f);
    private float _strength = 1.25f;

    /// <param name="exact">Also check quotients, roots and remainders bit by bit.</param>
    /// <param name="doubles">The adapter calculates with double.</param>
    public void All(bool exact, bool doubles)
    {
        Basics();
        if (exact) Exact();
        if (doubles) Doubles(exact);
        Flow();
        Objects();
        Choices();
        Numbers();
        Functions();
        Arrays();
        Places();
        Sums();
        Casts();
        Rotations();
        Shared();
        Overrides();
        Comparers();
    }

    private static readonly float[] Limits = [1.2f, -.1f, 0, 255.5f, 300, -129, 127.9f, -128.9f, 32767.9f, -32768.9f, 40000, 65535.5f, 70000, 3e9f, -3e9f, 1e20f, float.NaN, float.PositiveInfinity, float.NegativeInfinity];

    /// <summary>Small whole numbers from real ones stop at their limits.</summary>
    private void Casts()
    {
        ints("float to small numbers", 5 * Limits.Length, r => Gpu.For(5, Limits.Length, (x, y) =>
        {
            float value = Limits[y];
            r[y * 5 + x] = x switch { 0 => (byte)value, 1 => (sbyte)value, 2 => (short)value, 3 => (ushort)value, _ => (char)value };
        }));
        ints("double to small numbers", 5 * Limits.Length, r => Gpu.For(5, Limits.Length, (x, y) =>
        {
            double value = Limits[y];
            r[y * 5 + x] = x switch { 0 => (byte)value, 1 => (sbyte)value, 2 => (short)value, 3 => (ushort)value, _ => (char)value };
        }));
        bytes("bright and dark colors", 600, r => Gpu.For(600, i => r[i] = (byte)((i - 100) * .004f * 255)));
        ints("whole numbers to small ones", N, r => Gpu.For(N, i => r[i] = (byte)(i * 7) + (sbyte)(i * 5) * 1000 + (short)(i * 9)));
    }

    /// <summary>Rotations of numbers whose sign changed just before.</summary>
    private void Rotations()
    {
        uints("rotations", 700, r => Gpu.For(7, 100, (x, y) => r[y * 7 + x] = x switch
        {
            0 => BitOperations.RotateLeft((uint)-y, 5),
            1 => BitOperations.RotateLeft(0u - (uint)y, 7),
            2 => BitOperations.RotateRight((uint)y * uint.MaxValue, 5),
            3 => BitOperations.RotateLeft(~(uint)y + 1, 13),
            4 => BitOperations.RotateLeft((uint)-(y & 7), y),
            5 => Turned((uint)-y),
            _ => (uint)-y << 11 ^ (uint)-y >> 21
        }));
        uints("rotations in several steps", 700, r => Gpu.For(7, 100, (x, y) =>
        {
            uint number = (uint)-y, high = number << 9, low = number >> 23, more = (uint)x << 10;
            r[y * 7 + x] = x switch { 0 => high | low, 1 => (high | more) | low, 2 => high | (more | low), 3 => high + more + low, 4 => (low ^ more) ^ high, 5 => number * 512 + low, _ => low };
        }));
        longs("rotations of long numbers", 300, r => Gpu.For(3, 100, (x, y) => r[y * 3 + x] = x switch
        {
            0 => (long)BitOperations.RotateLeft((ulong)-(long)y, 13),
            1 => (long)BitOperations.RotateRight(0ul - (ulong)y, y),
            _ => (long)((ulong)-(long)y << 40 | (ulong)-(long)y >> 24)
        }));

        uints("hashes that start from zero", N, r => Gpu.For(N, i =>
        {
            uint n = (uint)i;
            r[i] = Mixed(0, n, 0) ^ Mixed(n, 0, 0) * 3 ^ Mixed(0, 0, n) * 5 ^ Mixed(~n, 1, 0) * 7 ^ Chained(0, n) ^ Chained(n, 0);
        }));

        static uint Turned(uint x) => (x << 13) + (x >> 19);

        static uint Mixed(uint a, uint b, uint c)
        {
            c -= BitOperations.RotateLeft(b, 14);
            a ^= c;
            a -= BitOperations.RotateLeft(c, 11);
            b ^= a;
            b -= BitOperations.RotateLeft(a, 25);
            c ^= b;
            c -= BitOperations.RotateLeft(b, 16);
            a ^= c;
            a -= BitOperations.RotateLeft(c, 4);
            b ^= a;
            b -= BitOperations.RotateLeft(a, 14);
            c ^= b;
            return c - BitOperations.RotateLeft(b, 24);
        }

        static uint Chained(uint seed, uint value)
        {
            uint sum = 0;
            for (int k = 0; k < 3; k++)
            {
                sum = BitOperations.RotateLeft(seed - value * 2654435761, 13) - sum;
                sum = BitOperations.RotateRight(0 - sum, 7) * 5 + BitOperations.RotateLeft(sum ^ uint.MaxValue, 3);
            }
            return sum;
        }
    }

    /// <summary>One array that a loop knows under several types.</summary>
    private void Shared()
    {
        floats("an array of arrays and of objects", N, r =>
        {
            float[][] rows = [[1, 2, 3], [4, 5]];
            object[] same = rows;
            Gpu.For(N, i => r[i] = (same[i % 2] == null ? 5 : 0) + rows[i % 2].Length * 10 + rows[i % 2][i / 2 % 2]);
        });
        floats("an array behind an interface", N, r =>
        {
            Lamp[] all = [new() { Power = 1 }, new() { Power = 2 }, new() { Power = 3 }];
            (IReadOnlyList<Lamp> Members, float Size)[] groups = [(all, 10), (all, 20)];
            Gpu.For(N, i => r[i] = groups[i % 2].Size + all[i % 3].Power + (groups[i % 2].Members == null ? 100 : 0));
        });
        floats("rows that may be missing", N, r =>
        {
            float[,] map = { { 1, 2, 3 }, { 4, 5, 6 } };
            float[]?[] rows = [[1, 2], null, []];
            Gpu.For(N, i =>
            {
                float[,]? chosen = i % 2 == 0 ? map : null;
                float sum = 0;
                if (chosen != null)
                {
                    for (int k = 0; k < chosen.GetLength(1); k++) sum += chosen[i / 2 % 2, k];
                }
                if (rows[i % 3] is { } row) foreach (float value in row) sum += value * 10;
                r[i] = sum;
            });
        });
        ints("a missing array as an interface", N, r =>
        {
            float[]? none = null, some = [1, 2];
            Gpu.For(N, i =>
            {
                IReadOnlyList<float>? chosen = i % 2 == 0 ? none : some;
                r[i] = chosen == null ? 1 : 2;
            });
        });
        floats("null comes first", N, r =>
        {
            float[] row = [1, 2, 3];
            var lamp = new Lamp { Power = 4 };
            Gpu.For(N, i =>
            {
                float[]? chosen = null;
                Lamp? light = null;
                for (int k = 0; k < i % 3; k++)
                {
                    chosen = row;
                    light = lamp;
                }
                r[i] = (chosen == null ? -1 : chosen[i % 3]) + (light?.Power ?? -5);
            });
        });
    }

    private record Light(float Power)
    {
        public virtual float At(float distance) => Power / distance;
        public virtual Light Brighter => this with { Power = Power + 1 };
    }

    private record Cone(float Power, float Angle) : Light(Power)
    {
        public override float At(float distance) => Power * Angle / distance;
        public override Cone Brighter => this with { Angle = Angle + 1 };
    }

    private sealed record Beam(float Power, float Angle) : Cone(Power, Angle)
    {
        public override Beam Brighter => this with { Power = Power * 2 };
    }

    private class Plank
    {
        public virtual int Kind() => 1;
        public virtual int Size(int x) => x;
        public virtual T Same<T>(T value) => value;
    }

    private class Board : Plank
    {
        public new virtual int Kind() => 2;
        public override int Size(int x) => x * 2;
    }

    private sealed class Shelf : Board
    {
        public override int Kind() => 3;
        public override T Same<T>(T value) => default!;
    }

    private class Rail { public virtual Light Lit() => new(1); }
    private class Track : Rail { public override Cone Lit() => new(2, 2); }
    private sealed class Wire : Track { public override Beam Lit() => new(3, 3); }
    private class Tunnel : Rail { public new virtual Light Lit() => new(4); }
    private sealed class Ring : Tunnel { public override Cone Lit() => new(5, 5); }

    /// <summary>The class of an object decides which method runs, also when an override returns a more specific type.</summary>
    private void Overrides()
    {
        floats("records behind a variable of their base", N, r =>
        {
            Light spot = new Cone(2, 3), beam = new Beam(5, 7), plain = new(9);
            Gpu.For(N, i => r[i] = (spot with { Power = i }).At(2) + (beam with { Power = i % 7 }).At(4) + (plain with { Power = 3 }).At(1) + beam.Brighter.At(1) + spot.Brighter.Brighter.At(2) + plain.Brighter.Power);
        });
        floats("records made in the loop", N, r => Gpu.For(N, i =>
        {
            Light light = new Cone(i % 100, 2);
            var next = light with { Power = i % 100 + 1 };
            r[i] = next.At(1) * 1000 + light.At(1);
        }));
        ints("a method that hides another one", N, r =>
        {
            var shelf = new Shelf();
            Plank plank = shelf;
            Board board = shelf;
            Gpu.For(N, i => r[i] = plank.Kind() + board.Kind() * 10 + plank.Size(i) * 100 + plank.Same(i) + new Board().Same(i));
        });
        floats("more and more specific results", N, r =>
        {
            Track track = new(), wire = new Wire();
            Rail first = track, second = wire, hidden = new Ring();
            var tunnel = (Tunnel)hidden;
            Gpu.For(N, i => r[i] = first.Lit().At(1) + second.Lit().At(1) * 10 + track.Lit().At(1) * 100 + wire.Lit().At(1) * 1000 + hidden.Lit().At(1) * 10_000 + tunnel.Lit().At(1) * 100_000);
        });
    }

    private sealed class Near : EqualityComparer<float>
    {
        public override bool Equals(float a, float b) => MathF.Abs(a - b) < .1f;
        public override int GetHashCode(float value) => 0;
    }

    private sealed class Badge(int id) : IEquatable<Badge>
    {
        private readonly int _id = id;
        public int One => 1;
        bool IEquatable<Badge>.Equals(Badge? other) => other != null && other._id == _id;
    }

    private struct Loose
    {
        public int A, B;
        public readonly bool Equals(Loose other) => A == other.A;
    }

    private struct Rounded(float value) : IEquatable<Rounded>
    {
        public float Value = value;
        public readonly bool Equals(Rounded other) => MathF.Round(Value) == MathF.Round(other.Value);
        public override readonly bool Equals(object? other) => other is Rounded value && Equals(value);
        public override readonly int GetHashCode() => 0;
    }

    private record struct Pack(float Size, Vector2 At, int? Kind);

    private struct Bundle
    {
        public Rounded Size;
        public Pack Pack;
    }

    /// <summary>What .NET asks when it compares two values.</summary>
    private void Comparers()
    {
        ints("comparers", N, r =>
        {
            var near = new Near();
            Badge?[] badges = [new(1), new(2), null, new(1)];
            Loose[] loose = [new() { A = 1, B = 2 }, new() { A = 1, B = 3 }, new() { A = 1, B = 2 }];
            Gpu.For(N, i =>
            {
                int sum = near.Equals(i * .01f, i * .01f + .05f) ? 1 : 0;
                if (EqualityComparer<float>.Default.Equals(i * .01f, i * .01f + .05f)) sum += 2;
                if (EqualityComparer<Badge>.Default.Equals(badges[i % 4], badges[i / 4 % 4])) sum += 4;
                if (EqualityComparer<Loose>.Default.Equals(loose[i % 3], loose[i / 3 % 3])) sum += 8;
                if (loose[i % 3].Equals(loose[i / 3 % 3])) sum += 16;
                if (EqualityComparer<Rounded>.Default.Equals(new(i % 10 * .3f), new(1))) sum += 32;
                if (EqualityComparer<Pack>.Default.Equals(new(i % 3, new(i % 2, 0), null), new(1, Vector2.Zero, i % 5 == 0 ? 1 : null))) sum += 64;
                if (EqualityComparer<Half>.Default.Equals((Half)(i % 3), (Half)1)) sum += 128;
                r[i] = sum;
            });
        });
    }

    /// <summary>Elements whose place the compiler of the adapter knows.</summary>
    private void Places()
    {
        ints("one fixed place", 5000, r => Gpu.For(1, i => r[1000] = i + 7));
        ints("fixed places one after another", 8, r => Gpu.For(1, i =>
        {
            r[0] = 10;
            r[1] = 11;
            r[2] = 12;
            r[3] = 13;
            r[4] = 14;
        }));
        ints("a table filled by one element", 40, r => Gpu.For(1, i =>
        {
            for (int k = 0; k < 16; k++) r[k] = k * k;
        }));
        threes("from one fixed place to another", 9, r =>
        {
            for (int i = 0; i < 9; i++) r[i] = new(i, i * 10, i * 100);
            Gpu.For(1, i => r[5] = r[6] + r[7]);
        });
        ints("counts in fixed places", 8, r => Gpu.For(N, i =>
        {
            Gpu.Add(r, 0, 1);
            if (i % 3 == 0) Gpu.Add(r, 3, 2);
            Gpu.Add(r, 5, i & 1);
        }));
        floats("sum in a fixed place", 8, r => Gpu.For(N, i => Gpu.Add(r, 3, .125f)));
        ints("largest value in a fixed place", 8, r => Gpu.For(N, i => Gpu.Max(r, 6, i)));
        ints("fixed place in columns and rows", 100, r => Gpu.For(9, 9, (x, y) =>
        {
            if (x == 3 && y == 5) r[77] = 5;
        }));
    }

    private void Basics()
    {
        ints("index", N, r => Gpu.For(N, i => r[i] = i * 3 - 7));
        ints("hash", N, r => Gpu.For(N, i => r[i] = Hash(i, i >> 3)));
        floats("captured numbers", N, r =>
        {
            float a = .5f;
            var v = new Vector3(1, 2, 3);
            int k = 5;
            Gpu.For(N, i => r[i] = a * i + v.Y * k + _strength);
        });
        floats("columns and rows", 200 * 100, r => Gpu.For(200, 100, (x, y) => r[y * 200 + x] = x * .25f + y));
        floats("part of a picture", 200 * 100, r => Gpu.For(13, 7, 150, 91, (x, y) => r[y * 200 + x] += x * .25f + y));
        ints("wide picture", 600_000 * 4, r => Gpu.For(600_000, 4, (x, y) => r[y * 600_000 + x] += x ^ y));
        ints("high picture", 4 * 600_000, r => Gpu.For(4, 600_000, (x, y) => r[y * 4 + x] += x ^ y));
        threes("vectors", N, r => Gpu.For(N, i => r[i] = Vector3.Lerp(_tint, Vector3.One, i / (float)N) * new Vector3(i, 1, 2) - Vector3.UnitY), 3e-7);
        threes("vectors without division", N, r => Gpu.For(N, i => r[i] = Vector3.Lerp(_tint, Vector3.One, i * .0001f) * new Vector3(i, 1, 2) - Vector3.UnitY));
        fours("four numbers", N, r => Gpu.For(N, i => r[i] = new Vector4(_tint * i, 1) + new Vector4(new Vector2(i, 2), 3, 4)));
        floats("parts of vectors", N, r => Gpu.For(N, i =>
        {
            var v = new Vector3(i, i * 2, i * 3);
            v.X += 1;
            v.Z = v.Y;
            r[i] = v.X + v.Y * v.Z;
        }));
        threes("parts of results", N, r => Gpu.For(N, i =>
        {
            r[i].X = i;
            r[i].Y += 2;
        }));
    }

    /// <summary>Any finite number of ordinary size.</summary>
    private static float Any(int i, int seed)
    {
        uint bits = (uint)Hash(i, seed);
        return BitConverter.UInt32BitsToSingle(bits & 0x807FFFFF | (bits >> 23 & 63) + 95 << 23);
    }

    private void Exact()
    {
        const int many = 4_000_000;
        ints("exact quotients", many, r => Gpu.For(many, i => r[i] = BitConverter.SingleToInt32Bits(Any(i, 1) / Any(i, 2))));
        ints("exact roots", many, r => Gpu.For(many, i => r[i] = BitConverter.SingleToInt32Bits(MathF.Sqrt(MathF.Abs(Any(i, 3))))));
        ints("exact lengths", many, r => Gpu.For(many, i => r[i] = BitConverter.SingleToInt32Bits(new Vector3(Any(i, 4), Any(i, 5), Any(i, 6)).Length())));
        threes("exact directions", many / 4, r => Gpu.For(many / 4, i => r[i] = Vector3.Normalize(new Vector3(Any(i, 4), Any(i, 5), Any(i, 6)))));
        floats("quotients at the edge", 64, r => Gpu.For(64, i => r[i] = Edge(i & 7) / Edge(i >> 3)));
        floats("remainder", N, r => Gpu.For(N, i => r[i] = (i - 10000) * .37f % 1.7f));
        floats("remainder of large numbers", N, r => Gpu.For(N, i => r[i] = (i - 10000) * 7.3e15f % (i % 9 * .37f)));
        ints("roots at the edge", 8, r => Gpu.For(8, i => r[i] = BitConverter.SingleToInt32Bits(MathF.Abs(MathF.Sqrt(MathF.Abs(Edge(i)))))));
    }

    private static float Edge(int i) => i switch { 0 => 0f, 1 => -0f, 2 => float.PositiveInfinity, 3 => float.NegativeInfinity, 4 => 1, 5 => -3, 6 => 1e30f, _ => 1e-7f };

    private static int Hash(int x, int y)
    {
        unchecked
        {
            uint h = (uint)(x * 374761393 + y * 668265263);
            h = (h ^ h >> 13) * 1274126177;
            return (int)(h ^ h >> 16);
        }
    }

    private static float Noise(int x, int y) => (Hash(x, y) & 0xffffff) / 16777216f;

    private static float Smooth(float x, float y)
    {
        int ix = (int)MathF.Floor(x), iy = (int)MathF.Floor(y);
        float fx = x - ix, fy = y - iy;
        fx = fx * fx * (3 - 2 * fx);
        fy = fy * fy * (3 - 2 * fy);
        float a = Noise(ix, iy), b = Noise(ix + 1, iy), c = Noise(ix, iy + 1), d = Noise(ix + 1, iy + 1);
        return a + (b - a) * fx + (c - a) * fy + (a - b - c + d) * fx * fy;
    }

    private void Flow()
    {
        ints("if and else", N, r => Gpu.For(N, i => r[i] = i % 3 == 0 ? i : i % 5 == 0 ? -i : 1));
        ints("and, or", N, r => Gpu.For(N, i => r[i] = i > 10 && (i & 4) != 0 || i % 7 == 2 ? 1 : 0));
        ints("loop", N, r => Gpu.For(N, i =>
        {
            int sum = 0;
            for (int k = 0; k < i % 50; k++) sum += k * i;
            r[i] = sum;
        }));
        ints("break and continue", N, r => Gpu.For(N, i =>
        {
            int sum = 0;
            for (int k = 0; k < 40; k++)
            {
                if ((k + i) % 3 == 0) continue;
                if (sum > 100) break;
                sum += k;
            }
            r[i] = sum;
        }));
        ints("nested loops", N, r => Gpu.For(N, i =>
        {
            int sum = 0;
            for (int a = 0; a < 6; a++)
                for (int b = a; b < 6; b++)
                {
                    if (b * a == i % 11) break;
                    sum += a * b + i;
                }
            r[i] = sum;
        }));
        ints("early return", N, r => Gpu.For(N, i => r[i] = First(i)));
        ints("return from loops", N, r => Gpu.For(N, i =>
        {
            for (int k = 0; k < 9; k++)
                for (int j = 0; j < 9; j++)
                    if (k * j == i % 64)
                    {
                        r[i] = k * 100 + j;
                        return;
                    }
            r[i] = -1;
        }));
        // Whole groups of neighbours leave these loops in the same turn.
        float[] steps = [0, 9, 30, 55, 90, 145];
        ints("leave a loop together", N, r => Gpu.For(N, i =>
        {
            for (int k = 1; k < steps.Length; k++)
                if (i / 100f < steps[k])
                {
                    r[i] = k;
                    return;
                }
            r[i] = -1;
        }));
        floats("read after leaving a loop", N, r => Gpu.For(N, i =>
        {
            float width = 7;
            for (int k = 1; k < steps.Length; k++)
                if (i / 100f < steps[k])
                {
                    width = steps[k] - steps[k - 1];
                    break;
                }
            r[i] = width;
        }));
        ints("while and do", N, r => Gpu.For(N, i =>
        {
            int n = i + 1, steps = 0;
            while (n != 1 && steps < 200)
            {
                n = (n & 1) == 0 ? n >> 1 : 3 * n + 1;
                steps++;
            }
            do steps++; while (steps % 4 != 0);
            r[i] = steps;
        }));
        ints("switch", N, r => Gpu.For(N, i => r[i] = (i % 9) switch { 0 => 5, 1 => i, 2 => i * 2, 3 => -1, 4 => i / 3, 7 => 9, _ => 0 }));
        ints("switch statement", N, r => Gpu.For(N, i =>
        {
            int v = 0;
            switch (i % 6)
            {
                case 0:
                    v = 1;
                    break;
                case 1:
                case 2:
                    v = i;
                    if (i % 4 == 0) break;
                    v++;
                    break;
                case 4:
                    r[i] = -5;
                    return;
                default:
                    v = 7;
                    break;
            }
            r[i] = v;
        }));
        ints("three ways by a remainder", N, r => Gpu.For(N, i =>
        {
            int row = Math.Clamp(i, 0, 40) % 2;
            if (row == 0) r[i] = 1;
            else if (row == 1) r[i] = 2;
            else r[i] = 3;
        }));
        ints("three ways by the lowest bit", N, r => Gpu.For(N, i =>
        {
            switch (Math.Max(i, 3) & 1)
            {
                case 0:
                    r[i] = 1000;
                    break;
                case 1:
                    r[i] = i;
                    return;
                default:
                    r[i] = 3000;
                    break;
            }
            int rest = i > 3 ? i : 7;
            rest -= rest >> 1 << 1;
            if (rest != 0) r[i] = rest != 1 ? 5 : 6;
        }));
        longs("three ways by the lowest bit in a loop", N, r => Gpu.For(N, i =>
        {
            long sum = 0;
            for (int k = 0; k < 6; k++)
                switch (Math.Min((long)k * i, i % 7) & 1)
                {
                    case 0:
                        sum += 10;
                        break;
                    case 1:
                        sum += i;
                        break;
                    default:
                        sum = -1;
                        break;
                }
            r[i] = sum;
        }));
        ints("switch that leaves a loop", N, r => Gpu.For(N, i =>
        {
            int v = i;
            for (int k = 0; k < i % 13; k++)
                switch ((i + k) * 7 % 11)
                {
                    case 0:
                        v += 3;
                        break;
                    case 1:
                        r[i] = v * 2;
                        return;
                    case 2:
                        r[i] = v + 5;
                        return;
                    case 4:
                        r[i] = v - 7;
                        return;
                    default:
                        r[i] = -v;
                        return;
                }
            r[i] = v + 1000;
        }));
        ints("switch that leaves one or two loops", N, r => Gpu.For(N, i =>
        {
            int v = 0;
            for (int row = 0; row < 5; row++)
            {
                for (int k = 0; k < 6; k++)
                {
                    v += k + row;
                    switch ((i ^ v) % 9)
                    {
                        case 0:
                        case 1:
                            goto next;
                        case 2:
                            goto done;
                        case 3:
                            v *= 2;
                            break;
                        case 5:
                            r[i] = -v;
                            return;
                        case 6:
                            goto next;
                    }
                }
                v += 100;
            next:
                v++;
            }
            v += 1000;
        done:
            r[i] = v;
        }));
        ints("goto", N, r => Gpu.For(N, i =>
        {
            int k = 0;
        again:
            k++;
            if (k * k < i % 90) goto again;
            r[i] = k;
        }));
        Short();
    }

    private struct Box
    {
        public Vector3 Low, High;
        public int Count;
    }

    /// <summary>Choices so small that the adapter calculates both sides, and values that it keeps without a variable.</summary>
    private void Short()
    {
        ints("short choices in a row", N, r => Gpu.For(N, i =>
        {
            int a = i & 15, b = i >> 4 & 15, c = i >> 8 & 15, sum = 0;
            if (a > b) (a, b) = (b, a);
            if (b > c) (b, c) = (c, b);
            if (a > b) (a, b) = (b, a);
            if (a == b || b == c) sum += 1000;
            else if (a + 1 == b && b + 1 == c || a == 0) sum -= 1000;
            if ((i & 1) == 0)
            {
                sum ^= a;
                if ((i & 2) == 0) sum += b;
                else sum -= c;
            }
            r[i] = sum * 4096 + a * 256 + b * 16 + c;
        }));
        ints("choices that keep away from mistakes", N, r => Gpu.For(N, i =>
        {
            // The other side would read outside the table or divide by zero.
            int k = i % 200 - 40, d = i % 5, part = d != 0 ? i / d : -1;
            float value = k >= 0 && k < Table.Length ? Table[k] : 0;
            if (d != 0 && i % d == 1 && k >= 0 && k < Table.Length && Table[k] > .5f) part++;
            r[i] = part * 2 + (value > 0 ? 1 : 0);
        }));
        threes("choices that change one part", N, r => Gpu.For(N, i =>
        {
            var at = new Vector3(i % 7, i % 11, i % 13);
            var box = new Box { Low = at, High = at * 2, Count = i };
            if (at.X > at.Y) at.X = at.Y;
            else at.Z++;
            if (i % 3 == 0) box.High.Y = at.X;
            else if (i % 3 == 1)
            {
                box.Low = box.High;
                box.Count = -1;
            }
            var copy = box;
            copy.High.X = 5;
            if (copy.Count < 0) copy.Low.Z = box.High.X;
            r[i] = box.Low + copy.Low * 100 + (box.High - copy.High) * 10000 + new Vector3(copy.Count, at.X, at.Z);
        }));
        ints("values that loops leave alone", N, r => Gpu.For(N, i =>
        {
            int kept = i * 3, changed = i, last = -1;
            for (int k = 0; k < 8; k++)
            {
                int before = changed;
                if ((changed & 1) == 0) changed >>= 1;
                else changed = changed * 3 + 1;
                for (int j = k; j < 3; j++)
                {
                    if (before == j)
                    {
                        last = j;
                        break;
                    }
                    changed += kept & j;
                }
                if (changed == kept) break;
            }
            r[i] = kept + changed * 7 + last;
        }));
        floats("a choice between long ways", N, r => Gpu.For(N, i =>
        {
            float x = i * .01f, y = x > 100 ? MathF.Sqrt(x) : x < 30 ? Curve(x, 3) : Curve(-x, 9);
            r[i] = y < 0 ? -y : y;
        }), 1e-5);
    }

    private static float Curve(float x, int steps)
    {
        float sum = 0, sign = 1;
        for (int k = 1; k <= steps; k++)
        {
            sum += sign / (k + MathF.Abs(x));
            sign = -sign;
        }
        return x < 0 ? -sum : sum;
    }

    /// <summary>Numbers that need all their 64 bits.</summary>
    private void Doubles(bool exact)
    {
        double[] near = [2147483520, 2147483646, 2147483000, -5, double.NaN, 1 + 1e-12, 0, -0.0];
        floats("tolerance of doubles", 100, r => Gpu.For(100, i => r[i] = (float)Root(i + 2)));
        floats("limits of doubles", 8, r => Gpu.For(8, i =>
        {
            double x = near[i];
            r[i] = (float)(Math.Clamp(x, -1, 2147483647.0) - x) * 100 + (float)(Math.Min(x, 1 + 2e-12) - 1) * 1e10f + (float)(1 / Math.Max(x, -0.0));
        }));
        longs("doubles to whole", 16, r => Gpu.For(16, i => r[i] = i < 8 ? (int)near[i] : (long)(near[i - 8] * 4294967295.0)));
        if (exact) floats("remainder of doubles", N, r => Gpu.For(N, i => r[i] = (float)((i - 10000) * .37 % .1 + (i - 10000) * 3.7e40 % (i % 9 * 7.1))));
    }

    private static int First(int i)
    {
        if (i % 2 == 0) return i / 2;
        for (int k = 3; k < 30; k += 2) if (i % k == 0) return -k;
        return i > 5000 ? 1 : 0;
    }

    private readonly record struct Lens(Vector3 Eye, Vector3 Forward, float Zoom)
    {
        public Vector2 At(Vector3 p)
        {
            var d = p - Eye;
            float depth = Vector3.Dot(d, Forward);
            return new Vector2(d.X, d.Y) * (Zoom / MathF.Max(.1f, depth));
        }
    }

    private sealed class Lamp
    {
        public Vector3 At;
        public float Power;
        public Vector3 Color { get; init; } = Vector3.One;
        public float[] Fade = [1, .5f, .25f, .125f];
        public Lamp? Next;
        public Vector3 Light(Vector3 p)
        {
            var d = At - p;
            float r = d.Length();
            return Color * (Power * Fade[Math.Min(3, (int)r)] / (1 + r * r));
        }
    }

    private abstract class Shape
    {
        public abstract float Distance(Vector3 p);
        public virtual float Extra => 1;
    }

    private sealed class Ball(Vector3 at, float r) : Shape
    {
        public override float Distance(Vector3 p) => Vector3.Distance(p, at) - r;
    }

    private void Objects()
    {
        twos("structure with methods", N, r =>
        {
            var lens = new Lens(new(1, 2, -5), Vector3.UnitZ, 3);
            Gpu.For(N, i => r[i] = lens.At(new(i, i * .5f, i % 100)));
        }, 3e-7);
        threes("one object", N, r =>
        {
            var lamp = new Lamp { At = new(1, 2, 3), Power = 4 };
            Gpu.For(N, i => r[i] = lamp.Light(new Vector3(i % 13, i % 7, i % 5)));
        }, 3e-7);
        threes("many objects", N, r =>
        {
            var lamps = Enumerable.Range(0, 7).Select(k => new Lamp { At = new(k, k % 3, 1), Power = k + 1, Color = new(1, k * .1f, .5f) }).ToArray();
            lamps[2].Next = lamps[5];
            Gpu.For(N, i =>
            {
                var sum = Vector3.Zero;
                var p = new Vector3(i % 13, i % 7, i % 5);
                foreach (var lamp in lamps)
                {
                    sum += lamp.Light(p);
                    if (lamp.Next is { } next) sum += next.Light(p) * .5f;
                }
                r[i] = sum;
            });
        }, 1e-6);
        floats("virtual methods", N, r =>
        {
            Shape shape = new Ball(new(1, 2, 3), 2);
            Gpu.For(N, i => r[i] = shape.Distance(new(i, 0, 0)) + shape.Extra);
        }, 1e-6);
        int rate = 5;
        ints("delegates that the compiler keeps", 16, r => Gpu.For(16, i => r[i] = Folded(i & 3, x => x * rate) + Folded(i & 7, Tripled) + Folded(i, x => x + 1)));
        floats("delegate", N, r =>
        {
            float scale = 3;
            Func<float, float> curve = x => x * x * scale;
            Gpu.For(N, i => r[i] = curve(i * .01f));
        });
        floats("local functions", N, r =>
        {
            float scale = 3;
            Gpu.For(N, i =>
            {
                float bias = i % 4;
                r[i] = Bend(i * .01f) + Bend(2);
                float Bend(float x) => x * scale + bias;
            });
        });
        floats("tuples", N, r => Gpu.For(N, i =>
        {
            var (a, b) = Split(i);
            (a, b) = (b, a);
            r[i] = a - b * 2;
        }));
        floats("maybe a value", N, r => Gpu.For(N, i =>
        {
            Vector2? v = Maybe(i);
            r[i] = v is { } p ? p.X + p.Y : -1;
            if (v.HasValue) r[i] += v.Value.X;
        }));
        floats("ref and out", N, r => Gpu.For(N, i =>
        {
            float a = i, b = 2;
            Swap(ref a, ref b);
            Both(i, out float c, out var d);
            r[i] = a * 3 + b + c * d.Y;
        }));
        floats("array of structures", N, r =>
        {
            var list = new (Vector2 At, float Size, int Kind)[] { (new(1, 2), 3, 1), (new(4, 5), 6, 0), (new(7, 8), 9, 2) };
            Gpu.For(N, i =>
            {
                float sum = 0;
                foreach (var (at, size, kind) in list) sum += kind == i % 3 ? at.X * size : at.Y + i;
                r[i] = sum;
            });
        });
        floats("tuples with objects", N, r =>
        {
            var list = new (Lamp Lamp, float Weight)[] { (new Lamp { Power = 2 }, .5f), (new Lamp { Power = 7 }, .25f) };
            Gpu.For(N, i =>
            {
                float sum = 0;
                foreach (var (lamp, weight) in list) sum += lamp.Power * weight * i;
                r[i] = sum;
            });
        });
        ints("records", N, r =>
        {
            var tone = new Tone("a", new(1, 2, 3), float.NaN);
            var same = new Tone(string.Concat("", "a".AsSpan()), new(1, 2, 3), float.NaN);
            var other = new Tone(tone.Name, new(1, 2, 4), 5);
            Plate[] plates = [new(tone, 1, 2, new() { A = 1 }), new(same, 1, 2, new() { A = 1 }), new(other, 1, 2, new() { A = 1 }), new(tone, 1, 2, new() { A = 1, D = Table }), new(null, 1, 2, new() { A = 1 })];
            var first = plates[0];
            Gpu.For(N, i =>
            {
                int sum = 0, bit = 1;
                foreach (var plate in plates)
                {
                    if (plate == first) sum += bit;
                    bit *= 2;
                    if (plate != plates[^1]) sum += bit;
                    bit *= 2;
                    if (plate == plates[i % 5]) sum += bit;
                    bit *= 2;
                }
                var spot = new Spot(i % 3, new(i % 2, 0));
                if (spot == new Spot(1, new(1, 0))) sum += bit;
                if ((i % 4, i % 3) == (2, 1)) sum += bit * 2;
                r[i] = sum;
            });
        });
        ints("nested lambda", N, r => Gpu.For(N, i =>
        {
            int total = 0;
            Each(4, k => k * i + total);
            r[i] = Each(4, k => k * i + 1);
        }));
    }

    private sealed class Cube(float size) : Shape
    {
        public override float Distance(Vector3 p) => Vector3.Abs(p).X - size;
        public override float Extra => base.Extra + size;
    }

    private sealed class Mark
    {
        public int Kind;
        public float Size = 2;
        public float[]? Row;
        public Lamp? Lamp;
    }

    private enum Far : long { Near = 3, Out = 1L << 40 }

    private struct Item
    {
        public float? Size;
        public IReadOnlyList<float> Values;
        public object Tag;
        public Far Far;
        public Lamp? Lamp;
        public Vector2? At;
        public Item Moved(float by) => this with { Size = Size + by };
    }

    private static readonly float? Bias = .5f;
    private static readonly Vector3? Nowhere = null;
    private static bool IsSupported => Table.Length == 97;

    private static ref readonly Item Pick(Item[] items, int at)
    {
        if (at < 0) throw new ArgumentOutOfRangeException(nameof(at));
        return ref items[at % items.Length];
    }

    /// <summary>References that depend on the element.</summary>
    private void Choices()
    {
        floats("one of two arrays", N, r =>
        {
            using var even = new GpuArray<float>([1, 2, 3]);
            using var odd = new GpuArray<float>([10, 20, 30, 40]);
            float[]? none = null;
            float[] some = [.1f, .2f];
            Gpu.For(N, i =>
            {
                var row = i % 2 == 0 ? even : odd;
                r[i] = row[i % row.Length] + (none ?? some)[i % 2];
            });
        });
        floats("one of two results", N, r =>
        {
            using var low = new GpuArray<float>(N);
            using var high = new GpuArray<float>(N);
            low.Span.Fill(5);
            Gpu.For(N, i =>
            {
                ref float cell = ref low[i];
                for (int k = 1; k < 3; k++)
                {
                    cell += k;
                    cell = ref high[i];
                }
                (i % 2 == 0 ? low : high)[i] += .5f;
            });
            Gpu.For(N, i => r[i] = low[i] * 100 + high[i]);
        });
        floats("one of two objects", N, r =>
        {
            Lamp red = new() { Power = 2 }, blue = new() { Power = 3, Fade = [4, 3, 2, 1, 0] };
            Lamp?[] lamps = [red, null, blue];
            Gpu.For(N, i =>
            {
                var lamp = i % 2 == 0 ? red : blue;
                var fade = lamp.Fade;
                var next = lamps[i % 2 * 2] ?? throw new InvalidOperationException("No lamp");
                var last = lamps[i % 3];
                r[i] = fade[i % fade.Length] + next.Power * next.Fade[1] + (last == null ? -1 : last.Power);
            });
        });
        floats("long list of objects", 64, r =>
        {
            Lamp? first = null;
            for (int k = 0; k < 5000; k++) first = new() { Power = k & 7, Next = first };
            Gpu.For(64, i =>
            {
                float sum = i;
                for (var lamp = first; lamp != null; lamp = lamp.Next) sum += lamp.Power;
                r[i] = sum;
            });
        });
        floats("many small arrays", N, r =>
        {
            var rows = Enumerable.Range(0, 3000).Select(k => new[] { k, k * .5f, -k }).ToArray();
            Gpu.For(N, i => r[i] = rows[i % rows.Length][i % 3]);
        });
        floats("structures with references", N, r =>
        {
            Item[] items =
            [
                new() { Size = 3, Values = Table, Tag = Table, Far = Far.Out, Lamp = new() { Power = 4 }, At = new(5, 6) },
                new() { Size = null, Values = [], Tag = 5, Far = Far.Near, Lamp = null, At = null }
            ];
            Gpu.For(N, i =>
            {
                ref readonly var item = ref Pick(items, i);
                float sum = item.Size ?? -1;
                if (item.Far == Far.Out) sum += 10;
                if (item.Lamp is { } lamp) sum += lamp.Power * 100;
                if (item.At is { } at) sum += at.Y * 1000;
                r[i] = sum + (items[0].Moved(i).Size ?? 0);
            });
        });
        ints("numbers from a long", N, r =>
        {
            Far[] all = [Far.Near, Far.Out, (Far)(-1)];
            var one = Far.Out;
            Gpu.For(N, i => r[i] = (int)((long)all[i % 3] >> 20) + (all[i % 3] == one ? 1 : 0));
        });
        floats("objects made in the loop", N, r =>
        {
            float[] row = [7, 8, 9];
            var lamp = new Lamp { Power = 5 };
            Gpu.For(N, i =>
            {
                var mark = new Mark();
                if (i % 2 == 0) mark.Kind = i;
                if (i % 3 == 0) mark.Row = row;
                if (i % 5 == 0) mark.Lamp = lamp;
                r[i] = mark.Kind + mark.Size + (mark.Row == null ? -1 : mark.Row[i % 3]) + (mark.Lamp?.Power ?? 0);
            });
        });
        floats("base methods", N, r =>
        {
            Shape shape = new Cube(3);
            Gpu.For(N, i => r[i] = shape.Distance(new(i, 0, 0)) + shape.Extra);
        });
        floats("fixed numbers that may be missing", N, r => Gpu.For(N, i => r[i] = i * (Bias ?? 9) + (Nowhere.HasValue ? 1 : 0) + (IsSupported ? 4 : 0)));
    }

    private sealed record Tone(string Name, Vector3 Color, float Power);
    private record struct Plain(float A, Vector3 B, Tone? C, float[]? D);
    private sealed record Plate(Tone? Tone, int Kind, long Size, Plain Rest);
    private readonly record struct Spot(int Kind, Vector2 At);

    private static int Folded(int count, Func<int, int> value)
    {
        int sum = 1;
        while (count > 0)
        {
            count--;
            sum = sum * 3 + value(count);
        }
        return sum;
    }

    private static int Tripled(int value) => value * 3;

    private static int Each(int count, Func<int, int> value)
    {
        int sum = 0;
        for (int i = 0; i < count; i++) sum += value(i);
        return sum;
    }

    private static (float, float) Split(int i) => (i * .5f, i + 1);
    private static Vector2? Maybe(int i) => i % 3 == 0 ? null : new Vector2(i, 1);

    private static void Swap(ref float a, ref float b) => (a, b) = (b, a);

    private static void Both(int i, out float c, out Vector2 d)
    {
        c = i * .5f;
        d = new(i, c);
    }

    private void Numbers()
    {
        ints("division", N, r => Gpu.For(N, i => r[i] = (i - 9000) / 7 * 100 + (i - 9000) % 7));
        ints("division of negatives", N, r => Gpu.For(N, i => r[i] = (9000 - i) / -7 * 100 + (9000 - i) % -7));
        uints("unsigned", N, r => Gpu.For(N, i =>
        {
            uint u = (uint)i * 2654435761u;
            r[i] = u / 1000 + u % 13 + (u >> 5) + (u > 2000000000u ? 1u : 0);
        }));
        longs("64 bits", N, r => Gpu.For(N, i =>
        {
            long v = (long)i * 5000000000L - 7;
            ulong u = (ulong)i * 0x9E3779B97F4A7C15ul;
            r[i] = v / 3 + (long)(u >> 33) + (v < 0 ? 1 : 0);
        }));
        ints("shorter numbers", N, r => Gpu.For(N, i =>
        {
            byte b = (byte)(i * 7);
            sbyte s = (sbyte)(i * 3);
            short h = (short)(i * 11);
            ushort u = (ushort)(i * 13);
            r[i] = b + s * 1000 + h - u;
        }));
        ints("real to whole", N, r => Gpu.For(N, i =>
        {
            float f = (i - 10000) * 543210.5f;
            float nan = i == 5 ? float.NaN : f;
            r[i] = (int)f ^ (int)nan ^ (byte)(int)(i * .37f);
        }));
        float[] edges =
        [
            float.PositiveInfinity, float.NegativeInfinity, float.NaN, 3e9f, -3e9f, 5e9f, 2147483648f, 2147483520f, -2147483648f, 4294967296f, 4294967040f,
            1e19f, 9.3e18f, 9.223372e18f, -9.4e18f, 1.8446744e19f, 1e30f, -1, -.9f, .9f, 255.9f, 256, 40000, -40000
        ];
        longs("real to whole at the edge", 5 * 24, r => Gpu.For(5 * 24, i =>
        {
            float f = edges[i % 24];
            r[i] = (i / 24) switch { 0 => (int)f, 1 => (uint)f, 2 => (long)f, 3 => (long)(ulong)f, _ => (byte)(int)f + 1000 * (short)(int)f };
        }));
        longs("long double to whole", 24, r => Gpu.For(24, i => r[i] = (int)(double)edges[i] + (long)(uint)(double)edges[i]));
        ints("bits of a half", N, r => Gpu.For(N, i => r[i] = BitConverter.HalfToInt16Bits((Half)((i - 10000) * .125f)) - BitConverter.HalfToUInt16Bits((Half)i)));
        floats("whole to real", N, r => Gpu.For(N, i =>
        {
            uint u = (uint)i * 2654435761u;
            r[i] = (i - 10000) / 3f + u;
        }), 3e-7);
        floats("double steps", N, r => Gpu.For(N, i =>
        {
            double d = i * .1 + 1e-3;
            r[i] = (float)(d * d / 3 - Math.Floor(d));
        }), 2e-6);
        bytes("bytes", N, r => Gpu.For(N, i => r[i] = (byte)Math.Clamp((int)(MathF.Sqrt(i) * 3 + .5f), 0, 255)));
        halves("half", N, r => Gpu.For(N, i => r[i] = (Half)(i * .125f)));
        ints("min, max, clamp", N, r => Gpu.For(N, i => r[i] = Math.Min(i, 700) + Math.Max(i - 5000, -3) * 7 + Math.Clamp(i, 100, 900) + Math.Abs(5000 - i)));
        floats("compare NaN", N, r => Gpu.For(N, i =>
        {
            float x = i % 3 == 0 ? float.NaN : i % 3 - 1.5f, same = x;
            r[i] = (x > 0 ? 1 : 0) + (x < 0 ? 2 : 0) + (!(x >= 0) ? 4 : 0) + (x != same ? 8 : 0) + MathF.Max(x, 2) * 0;
        }));
        float[] reals = [0, -0f, 1, -1, .5f, 1e25f, -1e25f, float.MaxValue, float.PositiveInfinity, float.NegativeInfinity, float.NaN, 3];
        ints("compare with methods", 144, r => Gpu.For(144, i =>
        {
            float a = reals[i / 12], b = reals[i % 12];
            r[i] = a.CompareTo(b) + (a.Equals(b) ? 10 : 0) + (i / 12).CompareTo(i % 12) * 100;
        }));
        int[] whole = [0, 1, -1, 2, -2, 7, -7, 31, 32, 33, 63, 64, -31, -32, 65535, -65536, 0x12345678, int.MaxValue, int.MinValue, int.MinValue + 1];
        longs("whole numbers at their ends", 400, r => Gpu.For(400, i =>
        {
            int a = whole[i / 20], b = whole[i % 20];
            uint c = (uint)a, d = (uint)b;
            int shifted = (a << b) ^ (a >> b) * 3 ^ (a >>> b) * 5 ^ (int)(c >> b) * 7;
            int divided = b == 0 || b == -1 ? 9 : a / b ^ a % b * 11;
            int less = (a < b ? 1 : 0) + (a <= b ? 2 : 0) + (c < d ? 4 : 0) + (c <= d ? 8 : 0);
            r[i] = shifted ^ divided ^ (d == 0 ? 3 : c / d ^ c % d * 13) ^ less << 20 ^ Math.BigMul(a, b) ^ (long)((ulong)c * d);
        }));
        long[] wide = [0, 1, -1, 7, -7, 1L << 31, 1L << 32, -(1L << 32), 0x123456789ABCDEF0, -0x123456789ABCDEF, uint.MaxValue, int.MinValue, long.MaxValue, long.MinValue, long.MinValue + 1, 64, 63, 33, -33, 5];
        longs("long numbers at their ends", 400, r => Gpu.For(400, i =>
        {
            long a = wide[i / 20], b = wide[i % 20];
            ulong c = (ulong)a, d = (ulong)b;
            int by = whole[i % 20];
            long shifted = (a << by) ^ (a >> by) * 3 ^ (a >>> by) * 5 ^ (long)(c >> by) * 7;
            long divided = b == 0 || b == -1 ? 9 : a / b ^ a % b * 11;
            int less = (a < b ? 1 : 0) + (a <= b ? 2 : 0) + (c < d ? 4 : 0) + (c <= d ? 8 : 0);
            r[i] = shifted ^ divided ^ (long)(d == 0 ? 3 : c / d ^ c % d * 13) ^ (long)less << 40 ^ a * b;
        }));
        ints("bit counting", N, r => Gpu.For(N, i => r[i] = BitOperations.PopCount((uint)i) + 100 * BitOperations.LeadingZeroCount((uint)i) + 10000 * BitOperations.TrailingZeroCount(i) + 1000000 * BitOperations.Log2((uint)i)));
        ints("bits of a real", N, r => Gpu.For(N, i => r[i] = BitConverter.SingleToInt32Bits(i * .1f) ^ (int)BitOperations.RotateLeft((uint)i, 7)));
        ints("precedence of sums", N, r => Gpu.For(N, i =>
        {
            float a = i * 1.1f, b = 3.3f, c = -a * b;
            r[i] = BitConverter.SingleToInt32Bits(a * b + c);
        }));
    }

    private void Functions()
    {
        const double close = 3e-6;
        floats("sin and cos", N, r => Gpu.For(N, i => r[i] = MathF.Sin((i - 10000) * .01f) + 2 * MathF.Cos((i - 10000) * .013f)), close);
        floats("sincos", N, r => Gpu.For(N, i =>
        {
            var (s, c) = MathF.SinCos(i * .003f);
            r[i] = s * 3 + c;
        }), close);
        floats("tan", N, r => Gpu.For(N, i => r[i] = MathF.Tan(i % 1500 * .001f)), 2e-5);
        float[] angles = [1234567, 1e7f, 98897664, 1e30f, -5e5f, 262143, 262145, float.MaxValue, 100000.5f, -8e15f, 65537, float.PositiveInfinity, -3.7e4f];
        threes("large angles", 13, r => Gpu.For(13, i => r[i] = new(MathF.Sin(angles[i]), MathF.Cos(angles[i]), MathF.Atan(MathF.Tan(angles[i])))), close);
        floats("many large angles", N, r => Gpu.For(N, i => r[i] = MathF.Sin((i - 10000) * 1317.7f) + 2 * MathF.Cos(i * 98765.4f)), close);
        floats("arc functions", N, r => Gpu.For(N, i =>
        {
            float x = i / (float)N * 2 - 1;
            r[i] = MathF.Asin(x) + MathF.Acos(x) * 2 + MathF.Atan(x * 9);
        }), close);
        floats("atan2", N, r => Gpu.For(N, i => r[i] = MathF.Atan2(i % 201 - 100, i / 201 - 50)), close);
        floats("exp and log", N, r => Gpu.For(N, i => r[i] = MathF.Exp(-i * .001f) + MathF.Log(i + 1) + MathF.Log2(i + 1) + MathF.Log10(i + 2)), close);
        floats("pow", N, r => Gpu.For(N, i => r[i] = MathF.Pow(i * .001f, 2.2f) + MathF.Pow(i % 100 * .01f, .45f)), 1e-5);
        fours("cube roots and hyperbolic functions", N, r => Gpu.For(N, i =>
        {
            float x = (i - 10000) * .002f;
            r[i] = new(MathF.Cbrt(x * 100), MathF.Sinh(x * .5f), MathF.Cosh(x * .5f), MathF.Tanh(x));
        }), 1e-5);
        float[] ends = [0, -0f, 1, -1, float.PositiveInfinity, float.NegativeInfinity, float.NaN];
        fours("functions at their ends", 7, r => Gpu.For(7, i => r[i] = new(MathF.Cbrt(ends[i]), MathF.Sinh(ends[i]), MathF.Cosh(ends[i]), MathF.Tanh(ends[i]))), close);
        fours("more functions at their ends", 7, r => Gpu.For(7, i => r[i] = new(MathF.Exp(ends[i]), MathF.Log(ends[i]), MathF.Log2(ends[i]), MathF.Atan(ends[i]))), close);
        floats("logarithms with a base", N, r => Gpu.For(N, i => r[i] = MathF.Log(i + 1, 3 + i % 5) + MathF.CopySign(i, 500 - i)), close);
        floats("rounding", N, r => Gpu.For(N, i =>
        {
            float x = (i - 10000) * .125f;
            r[i] = MathF.Floor(x) + MathF.Ceiling(x) * 2 + MathF.Round(x) * 4 + MathF.Truncate(x) * 8 + MathF.Sign(x);
        }));
        floats("square root", N, r => Gpu.For(N, i => r[i] = MathF.Sqrt(i) + MathF.ReciprocalSqrtEstimate(i + 1) * 0), 1e-6);
        threes("vector functions", N, r => Gpu.For(N, i =>
        {
            var a = new Vector3(i % 17 - 8, i % 11 - 5, i % 7 - 2.5f);
            var b = Vector3.Normalize(new Vector3(1, 2, 3));
            r[i] = Vector3.Cross(a, b) + Vector3.Reflect(a, b) * Vector3.Dot(a, b) + Vector3.Abs(a) + Vector3.Min(a, b) + Vector3.Clamp(a, -Vector3.One, Vector3.One) + a / 3 + new Vector3(a.Length(), a.LengthSquared(), Vector3.DistanceSquared(a, b));
        }), 2e-5);
        Vector3[] odd = [new(1, float.NaN, 3), new(float.NaN, 2, -1), new(-4, 5, float.PositiveInfinity), new(0, float.NaN, float.NaN)];
        threes("vectors with NaN", 64, r => Gpu.For(64, i =>
        {
            Vector3 a = odd[i & 3], b = odd[i >> 2 & 3], c = odd[i >> 4];
            r[i] = Vector3.Min(a, b) + Vector3.Max(b, c) * 10 + Vector3.Clamp(c, a, b) * 100;
        }));
        threes("products", N, r => Gpu.For(N, i =>
        {
            var a = new Vector3(i * .37f, i * -.11f, i % 7 - 2.5f);
            var b = new Vector3(.3f, .7f, i % 13);
            r[i] = Vector3.Cross(a, b) + new Vector3(Vector3.Dot(a, b), a.LengthSquared(), Vector3.DistanceSquared(a, b)) + new Vector3(Vector4.Dot(new(a, 1), new(b, 2)), Vector2.Dot(new(a.X, a.Y), new(b.X, b.Z)), 0);
        }));
        threes("matrix", N, r =>
        {
            var m = Matrix4x4.CreateRotationY(.7f) * Matrix4x4.CreateTranslation(1, 2, 3);
            Gpu.For(N, i => r[i] = Vector3.Transform(new(i % 17, i % 11, i % 7), m) + Vector3.TransformNormal(new(1, i % 3, 2), m));
        });
        threes("quaternion", N, r =>
        {
            var q = Quaternion.CreateFromYawPitchRoll(.3f, .7f, 1.1f);
            Gpu.For(N, i => r[i] = Vector3.Transform(new(i % 17, i % 11, i % 7), q));
        }, 3e-6);
        twos("transform of two numbers", N, r =>
        {
            var m = Matrix3x2.CreateRotation(.4f) * Matrix3x2.CreateTranslation(3, 4);
            Gpu.For(N, i => r[i] = Vector2.Transform(new(i % 17, i % 11), m));
        });
        floats("noise", 200 * 100, r => Gpu.For(200, 100, (x, y) => r[y * 200 + x] = Smooth(x * .13f, y * .17f) + Smooth(x * .5f, y * .6f) * .5f));
        floats("generic numbers", N, r => Gpu.For(N, i => r[i] = float.Lerp(1, 5, i * .001f) + float.Clamp(i, 3, 900) + float.Max(i, 50) + Math.Min(i * .5f, 80f) + int.Max(i, 3)), 1e-6);
        ints("tests of reals", N, r => Gpu.For(N, i =>
        {
            float x = i == 3 ? float.NaN : i == 4 ? float.PositiveInfinity : i;
            r[i] = (float.IsNaN(x) ? 1 : 0) + (float.IsInfinity(x) ? 2 : 0) + (float.IsFinite(x) ? 4 : 0) + (int.IsEvenInteger(i) ? 8 : 0);
        }));
    }

    private void Arrays()
    {
        floats("table", N, r => Gpu.For(N, i => r[i] = Table[i % Table.Length]));
        floats("ordinary array", N, r =>
        {
            var values = Enumerable.Range(0, 300).Select(k => k * .5f).ToArray();
            Gpu.For(N, i => r[i] = values[i % 300] + values.Length);
        });
        floats("arrays of short numbers", N, r =>
        {
            var b = Enumerable.Range(0, 300).Select(k => (byte)k).ToArray();
            var s = Enumerable.Range(0, 300).Select(k => (short)(k * -7)).ToArray();
            var c = "Duxel draws".ToCharArray();
            var flags = new[] { true, false, true };
            Gpu.For(N, i => r[i] = b[i % 300] + s[i % 300] + c[i % c.Length] + (flags[i % 3] ? .5f : 0));
        });
        floats("jagged array", N, r =>
        {
            var rows = Enumerable.Range(1, 9).Select(k => Enumerable.Range(0, k).Select(j => k + j * .1f).ToArray()).ToArray();
            Gpu.For(N, i =>
            {
                var row = rows[i % 9];
                float sum = 0;
                for (int k = 0; k < row.Length; k++) sum += row[k];
                r[i] = sum;
            });
        });
        floats("one loop after another", N, r =>
        {
            var middle = new GpuArray<float>(N);
            Gpu.For(N, i => middle[i] = i * .5f);
            Gpu.For(N, i => r[i] = middle[i] + middle[(i + 1) % N]);
            Gpu.For(N, i => middle[i] = -1);
            Gpu.For(N, i => r[i] += middle[i]);
        });
        floats("CPU between loops", N, r =>
        {
            var middle = new GpuArray<float>(N);
            Gpu.For(N, i => middle[i] = i * .5f);
            middle[7] = 100;
            foreach (ref float v in middle.Span) v += 1;
            Gpu.For(N, i => r[i] = middle[i]);
        });
        floats("array that changes", N, r =>
        {
            var values = new float[10];
            Gpu.For(N, i => r[i] = values[i % 10]);
            for (int k = 0; k < 10; k++) values[k] = k;
            Gpu.For(N, i => r[i] += values[i % 10]);
        });
        floats("list of results", N, r =>
        {
            var layers = Enumerable.Range(0, 3).Select(_ => new GpuArray<float>(N)).ToArray();
            for (int k = 0; k < 3; k++)
            {
                var layer = layers[k];
                int n = k + 1;
                Gpu.For(N, i => layer[i] = i * n);
            }
            Gpu.For(N, i => r[i] = layers[i % 3][i]);
        });
        floats("another array each time", N, r =>
        {
            for (int k = 0; k < 5; k++)
            {
                var values = Enumerable.Repeat((float)k, 100 + k).ToArray();
                Gpu.For(N, i => r[i] = r[i] * .5f + values[i % values.Length]);
            }
        });
        bytes("clear an odd number of bytes", 1001, r =>
        {
            using var marks = new GpuArray<byte>(1001);
            Gpu.For(1001, i => marks[i] = 7);
            marks.Clear();
            Gpu.For(1001, i => r[i] += (byte)(marks[i] + 1));
        });
        fours("structure in an array", N, r =>
        {
            var cells = new GpuArray<Cell>(N);
            Gpu.For(N, i => cells[i] = new() { Color = new(i, 1, 2), Kind = (byte)i, Flag = (short)-i, Far = i % 2 == 0 });
            Gpu.For(N, i =>
            {
                var c = cells[i];
                r[i] = new(c.Color * 2, c.Kind + c.Flag + (c.Far ? .5f : 0));
            });
        });
    }

    /// <summary>Loops that need the CPU, with the reason. They must give the same numbers there without being asked.</summary>
    /// <param name="doubles">The adapter calculates with double.</param>
    public static IEnumerable<(string Reason, Action<GpuArray<float>> Run)> Refused(bool doubles)
    {
        if (!doubles)
        {
            yield return ("comparing double values", r => Gpu.For(100, i => r[i] = (float)Root(i + 2)));
            yield return ("comparing double values", r => Gpu.For(100, i =>
            {
                double x = i;
                while (true)
                {
                    double next = (x + (i + 1) / Math.Max(x, 1)) / 2;
                    if (!(Math.Abs(next - x) > 1e-12)) break;
                    x = next;
                }
                r[i] = (float)x;
            }));
            yield return ("comparing double values", r => Gpu.For(100, i =>
            {
                double x = i;
                bool done = false;
                while (!done)
                {
                    double next = (x + (i + 1) / Math.Max(x, 1)) / 2;
                    done = Math.Abs(next - x) < 1e-12;
                    x = next;
                }
                r[i] = (float)x;
            }));
        }
        Shape ball = new Ball(new(1, 2, 3), 2), cube = new Cube(3);
        yield return ("is chosen while the loop runs", r => Gpu.For(100, i => r[i] = (i % 2 == 0 ? ball : cube).Distance(new(i, 1, 2))));
        Ball balls = new(Vector3.One, 1);
        Cube cubes = new(4);
        yield return ("is chosen while the loop runs", r => Gpu.For(100, i =>
        {
            Shape shape = i % 2 == 0 ? balls : cubes;
            r[i] = shape.Distance(new(i, 1, 2));
        }));
        Ball[] left = [balls];
        Cube[] right = [cubes];
        yield return ("arrays of different types", r => Gpu.For(100, i => r[i] = (i % 2 == 0 ? (Shape[])left : right)[0].Extra));
        Func<Vector3, Vector2> look = new Lens(new(1, 2, -5), Vector3.UnitZ, 3).At;
        yield return ("a structure that is used as an object", r => Gpu.For(100, i => r[i] = look(new(i, 1, 2)).X));
        yield return ("uses checked arithmetic", r => Gpu.For(100, i => r[i] = checked(i * 3)));
        yield return ("uses checked arithmetic", r => Gpu.For(100, i => r[i] = checked((byte)i)));
        yield return ("Unsafe.SkipInit is not available", r => Gpu.For(100, i =>
        {
            Unsafe.SkipInit(out float value);
            value = i;
            r[i] = value;
        }));
        var tight = new Tight[100];
        for (int i = 0; i < 100; i++) tight[i] = new() { Kind = (byte)i, Size = i * .5f };
        yield return ("is packed without its usual gaps", r => Gpu.For(100, i => r[i] = tight[i].Kind + tight[i].Size));
        var weights = new Weights[10];
        weights[3][2] = 5;
        yield return ("is an array inside a structure", r => Gpu.For(100, i => r[i] = weights[i % 10][i % 4]));
        IReadOnlyList<float> listed = new float[] { 1, 2, 3 };
        float[] plain = [4, 5, 6];
        yield return ("is used as", r => Gpu.For(100, i =>
        {
            float[] chosen = i % 2 == 0 ? (float[])listed : plain;
            r[i] = chosen.Length;
        }));
        yield return ("is used as", r => Gpu.For(100, i =>
        {
            IReadOnlyList<float>? chosen = null;
            if (i % 2 == 0) chosen = plain;
            r[i] = chosen == null ? 1 : 2;
        }));
        var mixed = new Mixed[100];
        for (int i = 0; i < 100; i++) mixed[i].Number = i;
        yield return ("has fields that share memory", r => Gpu.For(100, i => r[i] = mixed[i].Size + mixed[i].Number));
        yield return ("Rounded.Equals is not available", r => Gpu.For(100, i => r[i] = EqualityComparer<Bundle>.Default.Equals(new(), new() { Size = new(i), Pack = default }) ? 1 : 0));
        string first = "a", second = string.Concat("", "a".AsSpan());
        yield return ("two texts are compared as objects", r => Gpu.For(100, i => r[i] = ReferenceEquals(first, second) ? 1 : 0));
        yield return ("Console.WriteLine is not available inside the loop", r => Gpu.For(100, i =>
        {
            if (i == 200) Console.WriteLine(i);
            r[i] = 2 * i;
        }));
    }

    /// <summary>Loops that throw on the CPU. The adapter reports the same mistake after the loop.</summary>
    public static IEnumerable<(string Error, Action<GpuArray<float>> Run)> Broken()
    {
        float[] few = [1, 2, 3];
        int zero = 0, smallest = int.MinValue, minus = -1;
        long far = 1L << 32;
        Lamp?[] lamps = [new() { Power = 1 }, null];
        yield return ("index outside an array", r => Gpu.For(8, i => r[i] = few[i]));
        yield return ("index outside an array", r => Gpu.For(2, i => r[i] = few[far + i]));
        yield return ("index outside a vector", r => Gpu.For(8, i => r[i] = new Vector3(1, 2, 3)[i]));
        yield return ("object that is null", r => Gpu.For(8, i => r[i] = lamps[i % 2]!.Power));
        yield return ("divided by zero", r => Gpu.For(8, i => r[i] = i / zero));
        yield return ("smallest number by -1", r => Gpu.For(8, i => r[i] = smallest / minus));
        yield return ("smallest number by -1", r => Gpu.For(8, i => r[i] = smallest % minus));
        yield return ("the size of the smallest number", r => Gpu.For(8, i => r[i] = Math.Abs(smallest)));
        yield return ("minimum above the maximum", r => Gpu.For(8, i => r[i] = Math.Clamp(i, 4, zero)));
        yield return ("sign of NaN", r => Gpu.For(8, i => r[i] = MathF.Sign(few[0] / zero * zero)));
        yield return ("nothing at this place", r => Gpu.For(8, i => r[i] = i == 7 ? throw new InvalidOperationException("There is nothing at this place.") : i));

        // With the values that follow a mistake, these loops would never end.
        int wanted = 9;
        Lamp chain = new() { Power = 1, Next = new() { Power = 2 } };
        yield return ("index outside an array", r => Gpu.For(8, i =>
        {
            int k = 0;
            while (few[k] != wanted) k++;
            r[i] = k;
        }));
        yield return ("index outside an array", r => Gpu.For(8, i =>
        {
            int k = i;
            for (;;)
            {
                if (few[k] == wanted) break;
                if (few[k] == -5) return;
                k++;
            }
            r[i] = k;
        }));
        yield return ("index outside an array", r => Gpu.For(8, i =>
        {
            int k = 0;
            float sum = few[i];
            do
            {
                for (int n = 0; n < 3; n++) sum += k;
                k += sum > 1e9f ? 0 : 1;
            } while (r[k] != wanted);
            r[i] = sum;
        }));
        yield return ("index outside an array", r => Gpu.For(8, i =>
        {
            // Only the first of these searches finds something.
            for (int round = 0; round < 4; round++)
            {
                int k = 0;
                while (few[k % 3] != 3 + round) k++;
                r[i] += few[3 + k];
            }
        }));
        yield return ("index outside an array", r => Gpu.For(8, i =>
        {
            float sum = 0;
            for (int k = 0; k < 1 << 26; k++)
            {
                if (few[k] == wanted) break;
                sum = MathF.Sin(sum + k);
            }
            r[i] = sum;
        }));
        int most = 1 << 26;
        yield return ("index outside an array", r => Gpu.For(8, i =>
        {
            float sum = 0;
            for (int k = 0; k < most; k++)
            {
                if (few[k] == wanted) break;
                sum = MathF.Sin(sum + k);
            }
            r[i] = sum;
        }));
        yield return ("divided by zero", r => Gpu.For(8, i =>
        {
            float sum = 0;
            int end = most / zero;
            for (int k = 0; k < end; k++) sum = MathF.Sin(sum + k);
            r[i] = sum;
        }));
        yield return ("divided by zero", r => Gpu.For(8, i =>
        {
            float sum = 0;
            for (int k = 0; k < most / zero; k++) sum = MathF.Sin(sum + k);
            r[i] = sum;
        }));
        yield return ("index outside an array", r => Gpu.For(8, i =>
        {
            float sum = 0;
            for (int k = few.Length - 1; k >= 0; k += 32) sum = MathF.Sin(sum + few[k]);
            r[i] = sum;
        }));
        int[] ends = [3, 4, 1 << 26];
        var row = new Row(ends, 7);
        yield return ("index outside an array", r => Gpu.For(8, i =>
        {
            float sum = 0;
            for (int k = 0; k < row.Length; k++) sum = MathF.Sin(sum + k);
            r[i] = sum;
        }));
        yield return ("index outside an array", r => Gpu.For(8, i =>
        {
            float sum = 0;
            var pair = (Named: new Named { Kind = 3 }, Size: 1);
            for (int k = 0; k < pair.Named.Kind; k++)
            {
                pair.Named.Kind = ends[k * 3 + 1];
                sum = MathF.Sin(sum + k);
            }
            r[i] = sum;
        }));
        yield return ("index outside an array", r => Gpu.For(8, i =>
        {
            float sum = 0;
            int end = ends[i + 3];
            for (int k = 0; k < end; k++) sum = MathF.Sin(sum + k);
            r[i] = sum;
        }));
        yield return ("index outside an array", r => Gpu.For(8, i =>
        {
            float sum = 0;
            for (int k = -ends[i + 3]; k < i; k++) sum = MathF.Sin(sum + k);
            r[i] = sum;
        }));
        yield return ("object that is null", r => Gpu.For(8, i =>
        {
            var lamp = chain;
            while (lamp.Power != wanted) lamp = lamp.Next!;
            r[i] = lamp.Fade[0];
        }));

        // What stands for a missing object or array leads nowhere else.
        float[,] map = { { 1, 2, 3 }, { 4, 5, 6 } };
        float[]?[] rows = [[1, 2], null];
        Badge?[] badges = [new(1), null];
        Named?[] names = [new() { Kind = 3 }, null];
        yield return ("object that is null", r => Gpu.For(8, i =>
        {
            var lamp = lamps[i % 2]!;
            r[i] = lamp.Power * lamp.Fade[0];
        }));
        yield return ("outside an array", r => Gpu.For(8, i =>
        {
            float[,]? chosen = i % 2 == 0 ? map : null;
            r[i] = chosen![i / 8, 0] + 100;
        }));
        yield return ("array that is null", r => Gpu.For(8, i =>
        {
            float[,]? chosen = i % 2 == 0 ? map : null;
            for (int k = 0; k < chosen!.GetLength(0); k++) r[i] += 1;
        }));
        yield return ("array that is null", r => Gpu.For(8, i =>
        {
            foreach (float value in rows[i % 2]!) r[i] += value;
        }));
        yield return ("object that is null", r => Gpu.For(8, i => r[i] = badges[i % 2]!.One));
        yield return ("object that is null", r => Gpu.For(8, i =>
        {
            var name = names[i % 2];
            r[i] = EqualityComparer<Named>.Default.Equals(name, names[0]) ? 1 : 0;
            r[i] += name!.Kind;
        }));
        yield return ("no such place", r => Gpu.For(8, i => Even(r, i) += 1));
    }

    private static double Root(double value)
    {
        double low = 0, high = value;
        while (high - low > 1e-9)
        {
            double middle = (low + high) / 2;
            if (middle * middle < value) low = middle;
            else high = middle;
        }
        return low;
    }

    private static ref float Even(GpuArray<float> values, int index)
    {
        if (index % 2 == 1) throw new ArgumentException("There is no such place.");
        return ref values[index];
    }

    private sealed class Row(int[] ends, int at)
    {
        public int Length => ends[at];
    }

    private sealed class Named : IEquatable<Named>
    {
        public int Kind;
        public bool Equals(Named? other) => other != null && other.Kind == Kind;
        public override bool Equals(object? other) => Equals(other as Named);
        public override int GetHashCode() => Kind;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct Mixed
    {
        [FieldOffset(0)]
        public object? Tag;
        [FieldOffset(8)]
        public int Number;
        [FieldOffset(8)]
        public float Size;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct Tight
    {
        public byte Kind;
        public float Size;
    }

    [InlineArray(4)]
    private struct Weights
    {
        private float _first;
    }

    private struct Cell
    {
        public byte Kind;
        public Vector3 Color;
        public short Flag;
        public bool Far;
    }

    private void Sums()
    {
        ints("whole sum", 64, r => Gpu.For(N, i => Gpu.Add(r, i % 64, i)));
        floats("real sum", 64, r => Gpu.For(N, i => Gpu.Add(r, i % 64, i * .001f)));
        threes("vector sum", 500, r => Gpu.For(N, i =>
        {
            for (int k = 0; k < 3; k++) Gpu.Add(r, (i + k * 7) % 500, new Vector3(.25f, i * .0001f, -k));
        }));
        floats("smallest", 64, r =>
        {
            Gpu.For(64, i => r[i] = i < 8 ? float.PositiveInfinity : 1 - i);
            Gpu.For(N, i => Gpu.Min(r, i % 64, i % 64 == 9 ? float.NaN : i % 97 == 5 ? -0f : (Hash(i, 3) % 1000 - (i % 64 < 40 ? 0 : 500)) * .01f));
        });
        floats("largest", 64, r =>
        {
            Gpu.For(64, i => r[i] = i < 8 ? float.NegativeInfinity : 1 - i);
            Gpu.For(N, i => Gpu.Max(r, i % 64, i % 64 == 9 ? float.NaN : i % 97 == 5 ? -0f : -(Hash(i, 3) % 1000 - (i % 64 < 40 ? 0 : 500)) * .01f));
        });
        ints("smallest whole number", 64, r =>
        {
            Gpu.For(N, i => Gpu.Min(r, i % 64, Hash(i, 4) % 1000 - i % 64 * 100));
            Gpu.For(N, i => Gpu.Max(r, i % 64, Hash(i, 5) % 1000 - 900));
        });
        floats("sum, then more", 64, r =>
        {
            Gpu.For(N, i => Gpu.Add(r, i % 64, .5f));
            Gpu.For(64, i => r[i] *= 2);
            Gpu.For(N, i => Gpu.Add(r, i % 64, .25f));
        });
    }
}
