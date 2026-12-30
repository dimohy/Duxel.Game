using Duxel.Core;
using System.Numerics;

namespace Duxel.Game;

public sealed partial class VoxelWorld
{
    private const int RegionShift = 2;
    private const int RegionSize = ChunkSize << RegionShift;

    private sealed class Region
    {
        public readonly Dictionary<VoxelCoord, Chunk> Chunks = [];
        public readonly List<Part> Parts = [];
        public bool Dirty = true;
    }

    private readonly record struct Part(UiMeshGeometry Geometry, Vector3 Offset, int Chunks, int Faces);
    private Dictionary<VoxelCoord, Region>? _regions;

    private static VoxelCoord RegionKey(VoxelCoord key) =>
        new(key.X >> RegionShift, key.Y >> RegionShift, key.Z >> RegionShift);

    private void TrackRegion(VoxelCoord key, Chunk chunk)
    {
        if (_regions == null) return;
        var id = RegionKey(key);
        if (!_regions.TryGetValue(id, out var region)) _regions.Add(id, region = new());
        region.Chunks.Add(key, chunk);
        region.Dirty = true;
        chunk.Region = region;
    }

    private void RemoveChunk(VoxelCoord key, Chunk chunk)
    {
        _chunks.Remove(key);
        if (chunk.Region is not { } region) return;
        region.Chunks.Remove(key);
        if (region.Chunks.Count == 0) _regions!.Remove(RegionKey(key));
        else region.Dirty = true;
    }

    /// <summary>Batch nearby opaque chunks in 64³ regions. Fewer submissions for large, mostly
    /// static worlds at the cost of coarser culling and a cached copy of merged surfaces.
    /// DrawnChunks counts the chunks represented by submitted geometry, including shadow casters.</summary>
    public VoxelDrawStats DrawRegions(MeshBatch batch, in Matrix4x4 transform)
    {
        if (_regions == null)
        {
            _regions = [];
            foreach (var (key, chunk) in _chunks) TrackRegion(key, chunk);
        }

        int drawn = 0, built = 0, faces = 0, quads = 0;
        var white = new Material3D(Vector4.One);
        foreach (var (id, region) in _regions)
        {
            var origin = id.Origin * RegionSize;
            if (region.Dirty)
            {
                var bounds = MatrixProduct.Multiply(Matrix4x4.CreateTranslation(origin), transform);
                if (!batch.Visible(Vector3.Zero, new(RegionSize), bounds)) continue;
                built += RebuildRegion(region, origin);
            }
            foreach (var part in region.Parts)
            {
                var world = MatrixProduct.Multiply(Matrix4x4.CreateTranslation(origin + part.Offset), transform);
                if (!batch.Draw(part.Geometry, world, white)) continue;
                drawn += part.Chunks;
                faces += part.Faces;
                quads += part.Geometry.Indices.Length / 6;
            }
        }
        return new(drawn, built, faces, quads);
    }

    private int RebuildRegion(Region region, Vector3 origin)
    {
        // MeshFor also uses _scratchMesh. Finish per-chunk updates before joining geometry.
        region.Parts.Clear();
        int rebuilt = 0;
        foreach (var (key, chunk) in region.Chunks)
        {
            if (!chunk.Dirty) continue;
            MeshFor(key, chunk);
            rebuilt++;
        }

        // Cap the size of each merged buffer even for checkerboards. A lone mesh stays resident.
        const int maxVertices = 32768;
        int chunks = 0, faces = 0, vertices = 0;
        UiMeshGeometry? first = null;
        Vector3 offset = default;
        foreach (var (key, chunk) in region.Chunks)
        {
            if (chunk.Mesh.Geometry is not { } mesh) continue;
            if (vertices + mesh.Vertices.Length > maxVertices) Flush();
            var position = key.Origin * ChunkSize - origin;
            if (chunks == 0)
            {
                first = mesh;
                offset = position;
            }
            else
            {
                if (chunks == 1)
                {
                    _scratchMesh.Clear();
                    _scratchMesh.Append(first!, offset);
                }
                _scratchMesh.Append(mesh, position);
            }
            chunks++;
            vertices += mesh.Vertices.Length;
            faces += chunk.Mesh.Faces;
        }
        Flush();
        region.Dirty = false;
        return rebuilt;

        void Flush()
        {
            if (chunks == 0) return;
            region.Parts.Add(chunks == 1
                ? new(first!, offset, 1, faces)
                : new(_scratchMesh.Build(), Vector3.Zero, chunks, faces));
            vertices = faces = chunks = 0;
        }
    }
}
