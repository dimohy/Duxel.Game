using System.Numerics;
using System.Runtime.Intrinsics;

namespace Duxel.Game;

public sealed partial class VoxelWorld
{
    private readonly MeshBuilder _scratchMesh = new();

    // Each 16-cell X row is a bit mask. Bit n is set exactly when cell n is solid.
    private static uint Occupancy(byte[]? blocks, int offset)
    {
        if (blocks == null) return 0;
        var row = Vector128.LoadUnsafe(ref blocks[offset]);
        return ~Vector128.Equals(row, Vector128<byte>.Zero).ExtractMostSignificantBits() & 0xffffu;
    }

    private VoxelMesh BuildMesh(VoxelCoord key, Chunk chunk)
    {
        Span<uint> rows = stackalloc uint[Area];
        for (int i = 0; i < Area; i++) rows[i] = Occupancy(chunk.Blocks, i * ChunkSize);
        Span<short> masks = stackalloc short[(ChunkSize + 1) * Area];
        masks.Clear();
        Span<int> counts = stackalloc int[ChunkSize + 1];
        ReadOnlySpan<VoxelCoord> axes = [new(1, 0, 0), new(0, 1, 0), new(0, 0, 1)];
        var builder = _scratchMesh;
        builder.Clear();
        int faces = 0;
        for (int axis = 0; axis < 3; axis++)
        {
            int u = (axis + 1) % 3, v = (axis + 2) % 3;
            var normal = axes[axis];
            var before = _chunks.GetValueOrDefault(key + new VoxelCoord(-normal.X, -normal.Y, -normal.Z))?.Blocks;
            var after = _chunks.GetValueOrDefault(key + normal)?.Blocks;
            counts.Clear();
            for (int row = 0; row < Area; row++)
            {
                uint solid = rows[row];
                if (solid == 0) continue;
                int start = row * ChunkSize;
                if (axis == 0)
                {
                    // The two end bits belong to this chunk only when the neighbor is air.
                    uint transitions = solid ^ (solid << 1);
                    if (before != null && before[start + Mask] != 0) transitions &= ~1u;
                    if (after != null && after[start] != 0) transitions &= 0xffffu;
                    while (transitions != 0)
                    {
                        int x = BitOperations.TrailingZeroCount(transitions);
                        transitions &= transitions - 1;
                        masks[x * Area + row] = (short)(((solid >> x) & 1) != 0
                            ? -chunk.Blocks[start + x] : chunk.Blocks[start + x - 1]);
                        counts[x]++;
                    }
                    continue;
                }
                int y = row & Mask, z = row >> Shift;
                int plane = axis == 1 ? y : z;
                int stride = axis == 1 ? 1 : ChunkSize;
                uint next = plane == Mask ? Occupancy(after, (row - Mask * stride) * ChunkSize) : rows[row + stride];
                uint prev = plane == 0 ? Occupancy(before, (row + Mask * stride) * ChunkSize) : rows[row - stride];
                uint low = solid & ~prev, high = solid & ~next;
                counts[plane] += BitOperations.PopCount(low);
                counts[plane + 1] += BitOperations.PopCount(high);
                uint edges = low | high;
                while (edges != 0)
                {
                    int bit = BitOperations.TrailingZeroCount(edges);
                    edges &= edges - 1;
                    int index = plane * Area + (axis == 1 ? bit * ChunkSize + z : y * ChunkSize + bit);
                    byte color = chunk.Blocks[start + bit];
                    if ((low & (1u << bit)) != 0) masks[index] = (short)-color;
                    if ((high & (1u << bit)) != 0) masks[index + Area] = color;
                }
            }
            // Merge consumes every nonzero entry, so the next axis reuses clean masks.
            for (int plane = 0; plane <= ChunkSize; plane++)
            {
                if (counts[plane] == 0) continue;
                faces += counts[plane];
                Merge(builder, masks.Slice(plane * Area, Area), normal.Origin * plane, axes[u].Origin, axes[v].Origin, axis == 1);
            }
        }
        return faces == 0 ? default : new(builder.Build(), faces);
    }

    private void Merge(MeshBuilder builder, Span<short> mask, Vector3 origin, Vector3 u, Vector3 v, bool vertical)
    {
        for (int y = 0; y < ChunkSize; y++)
        {
            for (int x = 0; x < ChunkSize;)
            {
                int start = y * ChunkSize + x;
                short face = mask[start];
                if (face == 0) { x++; continue; }
                int w = 1, h = 1;
                while (x + w < ChunkSize && mask[start + w] == face) w++;
                while (y + h < ChunkSize && !mask.Slice(start + h * ChunkSize, w).ContainsAnyExcept(face)) h++;
                for (int row = 0; row < h; row++) mask.Slice(start + row * ChunkSize, w).Clear();

                var mat = _palette[Math.Abs(face) - 1];
                var color = !vertical ? mat.Side : face > 0 ? mat.Top : mat.Bottom;
                var p = origin + u * x + v * y;
                Vector3 a = u * w, b = v * h;
                if (face > 0) builder.Quad(p, p + a, p + a + b, p + b, color);
                else builder.Quad(p, p + b, p + a + b, p + a, color);
                x += w;
            }
        }
    }
}
