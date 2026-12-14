using Duxel.Core;
using System.Text;

namespace Duxel.Game;

public sealed partial class VoxelWorld
{
    private const uint Magic = 0x31565844; // DXV1, little endian

    /// <summary>Write a deterministic run-length encoded world, leaving the stream open.</summary>
    public void Save(Stream output)
    {
        using var writer = new BinaryWriter(output, Encoding.UTF8, leaveOpen: true);
        writer.Write(Magic);
        writer.Write((byte)_palette.Length);
        foreach (var mat in _palette)
        {
            writer.Write(mat.Top.Rgba);
            writer.Write(mat.Side.Rgba);
            writer.Write(mat.Bottom.Rgba);
        }
        writer.Write(_chunks.Count);
        foreach (var key in _chunks.Keys.OrderBy(p => p.X).ThenBy(p => p.Y).ThenBy(p => p.Z))
        {
            writer.Write(key.X);
            writer.Write(key.Y);
            writer.Write(key.Z);
            var blocks = _chunks[key].Blocks;
            for (int i = 0; i < Volume;)
            {
                byte id = blocks[i];
                int start = i++;
                while (i < Volume && blocks[i] == id) i++;
                writer.Write(id);
                writer.Write((ushort)(i - start));
            }
        }
    }

    /// <summary>Read one DXV1 world. Limit decompression before allocating chunks.
    /// The input remains open and positioned immediately after the world.</summary>
    public static VoxelWorld Load(Stream input, int maxChunks = 16384)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxChunks);
        using var reader = new BinaryReader(input, Encoding.UTF8, leaveOpen: true);
        if (reader.ReadUInt32() != Magic) throw new InvalidDataException("Expected a DXV1 world.");
        byte count = reader.ReadByte();
        if (count == 0) throw new InvalidDataException("Empty material palette.");
        Span<VoxelMaterial> palette = stackalloc VoxelMaterial[count];
        UiColor Color() => new(reader.ReadUInt32());
        for (int i = 0; i < count; i++) palette[i] = new(Color(), Color(), Color());

        int n = reader.ReadInt32();
        if (n < 0 || n > maxChunks) throw new InvalidDataException("Invalid chunk count or chunk budget exceeded.");
        var world = new VoxelWorld(palette);
        static bool Valid(int c) => c is >= -Limit / ChunkSize and < Limit / ChunkSize;
        for (int i = 0; i < n; i++)
        {
            var key = new VoxelCoord(reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32());
            var chunk = new Chunk();
            if (!Valid(key.X) || !Valid(key.Y) || !Valid(key.Z) || !world._chunks.TryAdd(key, chunk))
                throw new InvalidDataException("Out-of-range or duplicate chunk.");
            for (int pos = 0; pos < Volume;)
            {
                byte id = reader.ReadByte();
                int run = reader.ReadUInt16();
                if (id > count || run == 0 || run > Volume - pos) throw new InvalidDataException("Invalid voxel run.");
                if (id != 0)
                {
                    chunk.Blocks.AsSpan(pos, run).Fill(id);
                    chunk.Count += run;
                }
                pos += run;
            }
            if (chunk.Count == 0) throw new InvalidDataException("Empty chunk.");
            world.BlockCount += chunk.Count;
        }
        return world;
    }
}
