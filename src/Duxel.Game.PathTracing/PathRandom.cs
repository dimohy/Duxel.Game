using System.Numerics;

namespace Duxel.Game.PathTracing;

/// <summary>Evenly spread random numbers. The samples of one pixel form a Sobol sequence for every pair of numbers. Each pixel and each
/// pair has another order, as in Brent Burley, "Practical Hash-based Owen Scrambling" (2020).</summary>
internal struct PathRandom(uint sample, uint seed)
{
    private readonly uint _sample = sample, _seed = seed;
    private uint _dimension;

    public Vector2 Pair()
    {
        uint seed = Mix(_seed + ++_dimension * 0x9E3779B9u);
        uint index = Reverse(Shuffle(Reverse(_sample), seed));
        uint first = Reverse(Shuffle(index, Mix(seed ^ 0x5BF03635u)));
        // The second dimension of the sequence: bit q is the parity of all bits of the reversed index whose position is a subset of q.
        uint other = Reverse(index);
        other ^= other << 16;
        other ^= (other & 0x00FF00FFu) << 8;
        other ^= (other & 0x0F0F0F0Fu) << 4;
        other ^= (other & 0x33333333u) << 2;
        other ^= (other & 0x55555555u) << 1;
        uint second = Reverse(Shuffle(Reverse(other), Mix(seed ^ 0xA3EC647Bu)));
        return new(Unit(first), Unit(second));
    }

    public float Next() => Pair().X;

    /// <summary>One of several pairs that a path needs at once. Together they are spread as evenly as those of different paths.</summary>
    public readonly Vector2 Pair(uint one, uint of) => new PathRandom(_sample * of + one, Mix(_seed ^ 0xB7E15163u) + _dimension * 0xC2B2AE35u).Pair();

    private static float Unit(uint bits) => (bits >> 8) * (1f / 16777216f);

    /// <summary>Permute from the lowest bit up. On reversed bits this is an Owen scramble. Constants by Nathan Vegdahl.</summary>
    private static uint Shuffle(uint x, uint seed)
    {
        x ^= x * 0x3D20ADEAu;
        x += seed;
        x *= (seed >> 16) | 1;
        x ^= x * 0x05526C56u;
        x ^= x * 0x53A22864u;
        return x;
    }

    private static uint Reverse(uint x)
    {
        x = (x >> 16) | (x << 16);
        x = ((x >> 8) & 0x00FF00FFu) | ((x & 0x00FF00FFu) << 8);
        x = ((x >> 4) & 0x0F0F0F0Fu) | ((x & 0x0F0F0F0Fu) << 4);
        x = ((x >> 2) & 0x33333333u) | ((x & 0x33333333u) << 2);
        return ((x >> 1) & 0x55555555u) | ((x & 0x55555555u) << 1);
    }

    public static uint Mix(uint x)
    {
        x ^= x >> 16;
        x *= 0x7FEB352Du;
        x ^= x >> 15;
        x *= 0x846CA68Bu;
        return x ^ (x >> 16);
    }
}
