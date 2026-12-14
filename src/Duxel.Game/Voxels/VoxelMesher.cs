using System.Numerics;

namespace Duxel.Game;

public sealed partial class VoxelWorld
{
    private VoxelMesh BuildMesh(VoxelCoord key, Chunk chunk)
    {
        // Sweep each interface once. Sign selects winding, magnitude selects material.
        Span<short> mask = stackalloc short[Area];
        ReadOnlySpan<int> stride = [1, ChunkSize, Area];
        ReadOnlySpan<VoxelCoord> axes = [new(1, 0, 0), new(0, 1, 0), new(0, 0, 1)];
        var builder = new MeshBuilder();
        int faces = 0;
        for (int axis = 0; axis < 3; axis++)
        {
            int u = (axis + 1) % 3, v = (axis + 2) % 3;
            var normal = axes[axis];
            var before = _chunks.GetValueOrDefault(key + new VoxelCoord(-normal.X, -normal.Y, -normal.Z));
            var after = _chunks.GetValueOrDefault(key + normal);
            for (int plane = 0; plane <= ChunkSize; plane++)
            {
                var left = plane == 0 ? before?.Blocks : chunk.Blocks;
                var right = plane == ChunkSize ? after?.Blocks : chunk.Blocks;
                int offsetA = ((plane - 1) & Mask) * stride[axis], offsetB = (plane & Mask) * stride[axis];
                int n = 0, count = 0;
                for (int j = 0; j < ChunkSize; j++)
                    for (int i = 0; i < ChunkSize; i++)
                    {
                        int pos = i * stride[u] + j * stride[v];
                        int a = left?[offsetA + pos] ?? 0, b = right?[offsetB + pos] ?? 0;
                        // The neighboring chunk owns the reverse face at an outer boundary.
                        int face = b == 0 && plane != 0 ? a : a == 0 && plane != ChunkSize ? -b : 0;
                        mask[n++] = (short)face;
                        if (face != 0) count++;
                    }
                if (count == 0) continue;
                faces += count;
                Merge(builder, mask, normal.Origin * plane, axes[u].Origin, axes[v].Origin, axis == 1);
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
