using Duxel.Core;
using System.Numerics;

namespace Duxel.Game;

/// <summary>Integer location of a block or chunk. Y points up. A block spans [x,x+1) on each axis.</summary>
public readonly record struct VoxelCoord(int X, int Y, int Z)
{
    public Vector3 Origin => new(X, Y, Z);
    public VoxelCoord Chunk => new(X >> VoxelWorld.Shift, Y >> VoxelWorld.Shift, Z >> VoxelWorld.Shift);
    public static VoxelCoord operator +(VoxelCoord a, VoxelCoord b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
}

public readonly record struct VoxelMaterial(UiColor Top, UiColor Side, UiColor Bottom)
{
    public VoxelMaterial(UiColor color) : this(color, color, color) { }
}

/// <summary>Immutable local geometry of one chunk. Faces counts exposed unit squares before merging.</summary>
public readonly record struct VoxelMesh(UiMeshGeometry? Geometry, int Faces)
{
    public int Quads => (Geometry?.Indices.Length ?? 0) / 6;
}

public readonly record struct VoxelDrawStats(int DrawnChunks, int RebuiltChunks, int Faces, int Quads);

/// <summary>Sparse opaque blocks. Zero is air, positive IDs index the palette starting at one.
/// The simulation owns the world. Draw it from one or more cameras after editing.</summary>
public sealed partial class VoxelWorld
{
    internal const int Shift = 4;
    public const int ChunkSize = 1 << Shift;
    private const int Mask = ChunkSize - 1, Area = ChunkSize * ChunkSize, Volume = ChunkSize * Area;
    // Keep all integer corners of a unit block exactly representable in a float.
    public const int Limit = 1 << 23;

    private sealed class Chunk
    {
        public readonly byte[] Blocks = new byte[Volume];
        public int Count;
        public Region? Region;
        public bool Dirty
        {
            get;
            set
            {
                field = value;
                if (value && Region != null) Region.Dirty = true;
            }
        } = true;
        public VoxelMesh Mesh;
    }

    private readonly Dictionary<VoxelCoord, Chunk> _chunks = [];
    private VoxelMaterial[] _palette;
    public int ChunkCount => _chunks.Count;
    public long BlockCount { get; private set; }
    public long MeshBuilds { get; private set; }
    public ReadOnlySpan<VoxelMaterial> Palette => _palette;

    public VoxelWorld(ReadOnlySpan<VoxelMaterial> palette) => _palette = CopyPalette(palette);

    private static VoxelMaterial[] CopyPalette(ReadOnlySpan<VoxelMaterial> palette)
    {
        if (palette.Length is < 1 or > 255)
            throw new ArgumentOutOfRangeException(nameof(palette), "Supply 1 to 255 solid materials.");
        return palette.ToArray();
    }

    /// <summary>Preserve block IDs. Rebuild only chunks using a changed material on their next draw.</summary>
    public void SetPalette(ReadOnlySpan<VoxelMaterial> palette)
    {
        if (Palette.SequenceEqual(palette)) return;
        var next = CopyPalette(palette);
        if (next.Length < _palette.Length)
        {
            foreach (var chunk in _chunks.Values)
                if (chunk.Blocks.AsSpan().ContainsAnyExceptInRange((byte)0, (byte)next.Length))
                    throw new ArgumentException("Clear blocks using removed materials before shrinking the palette.", nameof(palette));
        }

        Span<bool> changed = stackalloc bool[256];
        changed.Clear();
        int common = Math.Min(next.Length, _palette.Length);
        for (int i = 0; i < common; i++) changed[i + 1] = next[i] != _palette[i];
        _palette = next;
        if (!changed.Contains(true)) return;
        foreach (var chunk in _chunks.Values)
        {
            if (chunk.Dirty) continue;
            foreach (byte id in chunk.Blocks)
            {
                if (!changed[id]) continue;
                chunk.Dirty = true;
                break;
            }
        }
    }

    public byte this[int x, int y, int z]
    {
        get => this[new VoxelCoord(x, y, z)];
        set => Set(new(x, y, z), value);
    }

    public byte this[VoxelCoord cell]
    {
        get => _chunks.TryGetValue(cell.Chunk, out var chunk) ? chunk.Blocks[Index(cell)] : (byte)0;
        set => Set(cell, value);
    }

    private static int Index(VoxelCoord cell) => (cell.X & Mask) + ((cell.Y & Mask) << Shift) + (cell.Z & Mask) * Area;
    private static bool InRange(int v) => v is >= -Limit and < Limit;

    /// <summary>Returns false on a no-op. Only a change in occupancy can expose a neighbor's faces.</summary>
    public bool Set(VoxelCoord cell, byte material)
    {
        if (material > _palette.Length) throw new ArgumentOutOfRangeException(nameof(material));
        if (!InRange(cell.X) || !InRange(cell.Y) || !InRange(cell.Z)) throw new ArgumentOutOfRangeException(nameof(cell));
        var key = cell.Chunk;
        if (!_chunks.TryGetValue(key, out var chunk))
        {
            if (material == 0) return false;
            _chunks.Add(key, chunk = new());
            TrackRegion(key, chunk);
        }

        int i = Index(cell);
        byte old = chunk.Blocks[i];
        if (old == material) return false;
        chunk.Blocks[i] = material;
        chunk.Dirty = true;
        if (material != 0 && old != 0) return true;
        int delta = material == 0 ? -1 : 1;
        BlockCount += delta;
        chunk.Count += delta;
        if (chunk.Count == 0) RemoveChunk(key, chunk);

        if ((cell.X & Mask) == 0) Touch(new(key.X - 1, key.Y, key.Z), i + Mask);
        if ((cell.X & Mask) == Mask) Touch(new(key.X + 1, key.Y, key.Z), i - Mask);
        if ((cell.Y & Mask) == 0) Touch(new(key.X, key.Y - 1, key.Z), i + Mask * ChunkSize);
        if ((cell.Y & Mask) == Mask) Touch(new(key.X, key.Y + 1, key.Z), i - Mask * ChunkSize);
        if ((cell.Z & Mask) == 0) Touch(new(key.X, key.Y, key.Z - 1), i + Mask * Area);
        if ((cell.Z & Mask) == Mask) Touch(new(key.X, key.Y, key.Z + 1), i - Mask * Area);
        return true;

        void Touch(VoxelCoord neighbor, int index)
        {
            if (_chunks.TryGetValue(neighbor, out var other) && other.Blocks[index] != 0) other.Dirty = true;
        }
    }

    /// <summary>Replace one 16³ chunk using local X, then Y, then Z order. An empty span unloads it.
    /// Coordinates identify the chunk, not the first cell. Returns false when unchanged.</summary>
    public bool ReplaceChunk(VoxelCoord chunk, ReadOnlySpan<byte> blocks)
    {
        static bool Valid(int v) => v is >= -(Limit / ChunkSize) and < Limit / ChunkSize;
        if (!Valid(chunk.X) || !Valid(chunk.Y) || !Valid(chunk.Z))
            throw new ArgumentOutOfRangeException(nameof(chunk));
        if (blocks.Length is not (0 or Volume)) throw new ArgumentException("Expected a full chunk or an empty span.", nameof(blocks));
        _chunks.TryGetValue(chunk, out var previous);
        if (previous != null && blocks.SequenceEqual(previous.Blocks)) return false;
        if (blocks.ContainsAnyExceptInRange((byte)0, (byte)_palette.Length))
            throw new ArgumentOutOfRangeException(nameof(blocks));
        int count = blocks.Length - blocks.Count((byte)0);
        if (previous == null && count == 0) return false;
        BlockCount += count - (previous?.Count ?? 0);
        if (count == 0) RemoveChunk(chunk, previous!);
        else
        {
            var data = previous ?? new Chunk();
            blocks.CopyTo(data.Blocks);
            data.Count = count;
            data.Dirty = true;
            _chunks[chunk] = data;
            if (previous == null) TrackRegion(chunk, data);
        }
        // Only a shared face can have exposed or hidden geometry.
        Touch(new(chunk.X - 1, chunk.Y, chunk.Z));
        Touch(new(chunk.X + 1, chunk.Y, chunk.Z));
        Touch(new(chunk.X, chunk.Y - 1, chunk.Z));
        Touch(new(chunk.X, chunk.Y + 1, chunk.Z));
        Touch(new(chunk.X, chunk.Y, chunk.Z - 1));
        Touch(new(chunk.X, chunk.Y, chunk.Z + 1));
        return true;

        void Touch(VoxelCoord key)
        {
            if (_chunks.TryGetValue(key, out var adjacent)) adjacent.Dirty = true;
        }
    }

    /// <summary>Read a box of blocks at once: X first, then Y, then Z. Everything outside the stored chunks is air.
    /// Call it on the thread that edits the world. Another thread can then work on the copy, for example to spread light.</summary>
    /// <param name="first">The block with the lowest coordinates.</param>
    /// <param name="blocks">Room for exactly one byte for each block of the box.</param>
    public void CopyTo(VoxelCoord first, VoxelCoord size, Span<byte> blocks)
    {
        static bool Valid(int start, int length) => start >= -2 * Limit && length >= 0 && (long)start + length <= 2 * Limit;
        if (!Valid(first.X, size.X) || !Valid(first.Y, size.Y) || !Valid(first.Z, size.Z))
            throw new ArgumentOutOfRangeException(nameof(size), "The box lies far outside the world or has a negative size.");
        if ((double)size.X * size.Y * size.Z != blocks.Length)
            throw new ArgumentException("Supply room for one byte for each block of the box.", nameof(blocks));
        if (blocks.IsEmpty) return;

        var end = first + size;
        var last = new VoxelCoord(end.X - 1, end.Y - 1, end.Z - 1).Chunk;
        for (int cz = first.Z >> Shift; cz <= last.Z; cz++)
        for (int cy = first.Y >> Shift; cy <= last.Y; cy++)
        for (int cx = first.X >> Shift; cx <= last.X; cx++)
        {
            _chunks.TryGetValue(new(cx, cy, cz), out var chunk);
            int left = Math.Max(first.X, cx << Shift), length = Math.Min(end.X, (cx + 1) << Shift) - left;
            for (int z = Math.Max(first.Z, cz << Shift); z < Math.Min(end.Z, (cz + 1) << Shift); z++)
            for (int y = Math.Max(first.Y, cy << Shift); y < Math.Min(end.Y, (cy + 1) << Shift); y++)
            {
                var row = blocks.Slice(left - first.X + size.X * (y - first.Y + size.Y * (z - first.Z)), length);
                if (chunk == null) row.Clear();
                else chunk.Blocks.AsSpan(Index(new(left, y, z)), length).CopyTo(row);
            }
        }
    }

    public VoxelMesh GetMesh(VoxelCoord chunk) =>
        _chunks.TryGetValue(chunk, out var data) ? MeshFor(chunk, data) : default;

    private VoxelMesh MeshFor(VoxelCoord key, Chunk chunk)
    {
        if (!chunk.Dirty) return chunk.Mesh;
        chunk.Mesh = BuildMesh(key, chunk);
        chunk.Dirty = false;
        MeshBuilds++;
        return chunk.Mesh;
    }

    /// <summary>Submit only visible chunks, including casters in the active shadow map.
    /// Call inside a MeshBatch.Begin/End pair.</summary>
    public VoxelDrawStats Draw(MeshBatch batch) => Draw(batch, Matrix4x4.Identity);

    public VoxelDrawStats Draw(MeshBatch batch, in Matrix4x4 transform)
    {
        int drawn = 0, built = 0, faces = 0, quads = 0;
        var white = new Material3D(Vector4.One);
        foreach (var (key, chunk) in _chunks)
        {
            if (!chunk.Dirty && chunk.Mesh.Geometry == null) continue;
            var world = MatrixProduct.Multiply(Matrix4x4.CreateTranslation(key.Origin * ChunkSize), transform);
            // For cached meshes Draw already tests the tighter geometry bounds.
            if (chunk.Dirty)
            {
                if (!batch.Visible(Vector3.Zero, new(ChunkSize), world)) continue;
                built++;
            }
            var mesh = MeshFor(key, chunk);
            if (mesh.Geometry == null || !batch.Draw(mesh.Geometry, world, white)) continue;
            drawn++;
            faces += mesh.Faces;
            quads += mesh.Quads;
        }
        return new(drawn, built, faces, quads);
    }
}
