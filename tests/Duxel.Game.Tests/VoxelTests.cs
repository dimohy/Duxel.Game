using System.Numerics;
using Duxel.Core;
using Duxel.Game;

internal static partial class Program
{
    private static void VoxelTests()
    {
        VoxelMaterial[] palette = [new(new(32, 160, 55), new(104, 89, 37), new(80, 68, 20)), new(new(60, 80, 90))];
        // Compare the row masks to individual neighboring cells at all six borders, including negative chunks.
        var reference = new VoxelWorld(palette);
        var rng = new Random(1601);
        VoxelCoord[] offsets = [new(-1,0,0), new(1,0,0), new(0,-1,0), new(0,1,0), new(0,0,-1), new(0,0,1)];
        foreach (int density in new[] { 0, 1, 40, 80, 99, 100 })
        {
            byte[] data = new byte[4096];
            foreach (var key in offsets.Append(default))
            {
                for (int i = 0; i < data.Length; i++) data[i] = rng.Next(100) < density ? (byte)rng.Next(1,3) : (byte)0;
                reference.ReplaceChunk(key, data);
            }
            int expected = 0;
            for (int i = 0; i < data.Length; i++)
            {
                var p = new VoxelCoord(i % 16, i / 16 % 16, i / 256);
                if (reference[p] == 0) continue;
                foreach (var delta in offsets) if (reference[p + delta] == 0) expected++;
            }
            var result = reference.GetMesh(default);
            float area = 0;
            if (result.Geometry is { } geo)
            {
                var v = geo.Vertices;
                for (int i = 0; i < v.Length; i += 4)
                    area += Vector3.Cross(v[i+1].Position - v[i].Position, v[i+3].Position - v[i].Position).Length();
            }
            Check(expected == result.Faces && area == expected, $"All six faces at density {density} percent");
        }
        var streamed = new VoxelWorld(palette);
        var cells = new byte[4096];
        cells[15 + 2 * 16 + 4 * 256] = 2;
        VoxelCoord left = new(-1, 0, 0);
        streamed[0, 2, 4] = 1;
        Check(streamed.GetMesh(default).Faces == 6 && streamed.ReplaceChunk(left, cells) &&
            streamed[-1, 2, 4] == 2 && streamed.BlockCount == 2 && streamed.GetMesh(default).Faces == 5 &&
            !streamed.ReplaceChunk(left, cells), "Apply a streamed chunk across zero and rebuild its shared face");
        cells[0] = 3;
        Throws<ArgumentOutOfRangeException>(() => streamed.ReplaceChunk(left, cells), "Invalid chunk is atomic");
        Throws<ArgumentException>(() => streamed.ReplaceChunk(left, new byte[8]), "Partial chunk");
        Check(streamed.BlockCount == 2 && streamed[-16, 0, 0] == 0 && streamed.ReplaceChunk(left, []) &&
            streamed.GetMesh(default).Faces == 6 && streamed.ChunkCount == 1 && streamed.BlockCount == 1 &&
            !streamed.ReplaceChunk(left, []), "Unload one chunk without retaining stale geometry");
        var world = new VoxelWorld(palette);
        Check(world.ChunkCount == 0 && !world.Set(default, 0), "Writing air does not allocate chunks");
        Throws<ArgumentOutOfRangeException>(() => world[0, 0, 0] = 3, "Unknown material");
        Throws<ArgumentOutOfRangeException>(() => world[VoxelWorld.Limit, 0, 0] = 1, "Unrepresentable cell");
        world[0, 0, 0] = 1;
        var cube = world.GetMesh(default);
        Check(cube is { Faces: 6, Quads: 6 } && cube.Geometry!.Vertices.ToArray().All(v =>
            Vector3.Dot(v.Normal, v.Position - new Vector3(.5f)) > 0 &&
            v.Color == (v.Normal.Y > 0 ? palette[0].Top : v.Normal.Y < 0 ? palette[0].Bottom : palette[0].Side)),
            "Outward normals and top, bottom and side materials");
        var west = new VoxelCoord(-1, 0, 0);
        world[west] = 2;
        Check(world.GetMesh(default).Faces == 5 && world.GetMesh(west).Faces == 5 && world.BlockCount == 2,
            "Hide interior faces across a negative chunk boundary even for unlike materials");
        var mesh = world.GetMesh(default);
        long builds = world.MeshBuilds;
        world[west] = 1;
        Check(world.GetMesh(default) == mesh && world.GetMesh(west).Faces == 5 && world.MeshBuilds == builds + 1,
            "Recoloring a border cell leaves its neighbor resident");
        world[west] = 0;
        Check(world.ChunkCount == 1 && world.GetMesh(default).Faces == 6 && world.GetMesh(west).Geometry == null,
            "Removing the last block retires its chunk and reveals the adjoining cell");

        for (int z = 0; z < 16; z++)
            for (int y = 0; y < 16; y++)
                for (int x = 0; x < 16; x++) world[x, y, z] = 1;
        Check(world.GetMesh(default) is { Faces: 1536, Quads: 6 } && world.BlockCount == 4096,
            "Merge 1536 exposed unit faces into six rectangles");
        world[7, 7, 7] = 0;
        Check(world.GetMesh(default) is { Faces: 1542, Quads: 12 }, "Internal cavity has its own six faces");
        world[900, 0, 0] = 2;
        var batch = new MeshBatch();
        batch.Begin(Camera3D.Perspective(new(0, 0, 800, 600), new(8, 8, 36), new(8)), Lighting3D.Daylight);
        builds = world.MeshBuilds;
        var stats = world.Draw(batch);
        Check(stats is { DrawnChunks: 1, RebuiltChunks: 0, Quads: 12 } && batch.Triangles == 24 && builds == world.MeshBuilds,
            "Cull before building an offscreen chunk and reuse unchanged geometry");

        var grouped = new VoxelWorld(palette);
        grouped[-1, 0, 0] = 1;
        grouped[0, 0, 0] = 1;
        grouped[16, 0, 0] = 2;
        grouped[63, 0, 0] = 1;
        grouped[64, 0, 0] = 2;
        grouped[900, 0, 0] = 1;
        var view = Camera3D.Perspective(new(0, 0, 800, 600), new(32, 10, 112), new(32, 0, 0));
        (VoxelDrawStats stats, int submitted) RenderRegions()
        {
            var pass = new MeshBatch();
            pass.Begin(view, Lighting3D.Daylight);
            var result = grouped.DrawRegions(pass, Matrix4x4.Identity);
            Check(pass.Triangles == result.Quads * 2, "Preserve region triangles");
            return (result, pass.Submitted);
        }
        Check(RenderRegions() == (new VoxelDrawStats(5, 5, 26, 26), 3), "Batch neighbors and cull distant regions");
        Check(RenderRegions() == (new VoxelDrawStats(5, 0, 26, 26), 3), "Reuse grouped meshes across frames");
        grouped[-1, 0, 0] = 0;
        grouped.ReplaceChunk(new(4, 0, 0), []);
        Check(RenderRegions() == (new VoxelDrawStats(3, 2, 18, 18), 1), "Unload empty regions, expose both boundaries");
        grouped.SetPalette([palette[1], palette[1]]);
        Check(RenderRegions().stats.RebuiltChunks == 2, "Rebuild only chunks using a changed material in a visible region");
        grouped[15, 0, 0] = 2;
        grouped.GetMesh(default);
        Check(RenderRegions() == (new VoxelDrawStats(3, 1, 22, 22), 1), "Direct mesh reads do not clear region invalidation");
        grouped.ReplaceChunk(new(-1, 0, 0), [.. Enumerable.Repeat((byte)1, 4096)]);
        Check(RenderRegions() == (new VoxelDrawStats(4, 2, 1556, 28), 2), "Stream a new negative region after drawing");

        var colors = new VoxelWorld(palette);
        colors[0, 0, 0] = 1;
        colors[16, 0, 0] = 2;
        var oldMesh = colors.GetMesh(default);
        var other = colors.GetMesh(new(1, 0, 0));
        colors.SetPalette([palette[1], palette[1]]);
        Check(colors.GetMesh(default).Geometry != oldMesh.Geometry &&
            colors.GetMesh(new(1, 0, 0)).Geometry == other.Geometry && colors.MeshBuilds == 3,
            "Recolor a material without rebuilding unrelated voxel chunks");
        Throws<ArgumentException>(() => colors.SetPalette([palette[0]]), "Keep material IDs used by existing blocks");
        Check(colors.Palette.Length == 2 && colors.Palette[0] == palette[1] && colors.BlockCount == 2,
            "Reject an incomplete palette without changing the world");

        var target = new VoxelWorld(palette);
        target[-1, 1, 0] = 1;
        var ray = new Ray3D(new(2, 1.5f, .5f), new(-2, 0, 0));
        Check(target.Raycast(ray, 2, out var hit) && !target.Raycast(ray, 1.99f, out _) &&
            hit.Distance == 2 && hit.Cell == new VoxelCoord(-1, 1, 0) && hit.Adjacent == new VoxelCoord(0, 1, 0),
            "Metric grid ray chooses the first face at the reach limit");
        target[hit.Adjacent] = 2;
        Check(target.Raycast(ray with { Origin = new(0, 1.5f, .5f) }, 1, out hit) && hit.Material == 1 && hit.Normal.X == 1,
            "On a shared plane pick in the direction of travel");
        Check(target.Raycast(ray with { Origin = new(.5f, 1.5f, .5f) }, 0, out hit) && hit.Normal == default,
            "Inside a block there is no adjacent placement face");
        target[1, 1, 0] = 1;
        Check(target.Raycast(new(new(.5f), new(1, 1, 0)), 5, out hit) && hit.Cell == new VoxelCoord(1, 1, 0),
            "Corner contact skips a block touched only at the edge");
        Throws<ArgumentException>(() => target.Raycast(default, 1, out _), "Reject a stationary grid ray");

        var walls = new VoxelWorld(palette);
        walls[-1, -1, -1] = 1;
        walls[1, 0, -1] = 2;
        var half = new Vector3(.25f, .9f, .25f);
        var landing = walls.MoveBox(new(-.5f, 12, -.5f), half, new(0, -20, 0));
        Check(landing.HitY && landing.Center.Y == .9f && !walls.IntersectsBox(landing.Center, half),
            "Fast drop stops on a thin floor in a negative chunk");
        var slide = walls.MoveBox(landing.Center, half, new(18, 0, -.25f));
        Check(slide.HitX && !slide.HitZ && slide.Center.X == .75f && slide.Center.Z == -.75f,
            "Slide along a wall without tunneling or catching on the floor");
        Check(walls.IntersectsBox(slide.Center + new Vector3(.1f, 0, 0), half), "Reject obstructed spawn");

        var random = new Random(323);
        for (int i = 0; i < 5500; i++)
            world[random.Next(-18, 19), random.Next(-4, 18), random.Next(-7, 17)] = (byte)random.Next(3);
        CompareVoxelFaces(world);
        using var saved = new MemoryStream();
        world.Save(saved);
        saved.Position = 0;
        var restored = VoxelWorld.Load(saved);
        using var again = new MemoryStream();
        restored.Save(again);
        Check(saved.Position == saved.Length && restored.BlockCount == world.BlockCount &&
            restored.ChunkCount == world.ChunkCount && restored.Palette.SequenceEqual(palette) &&
            saved.ToArray().AsSpan().SequenceEqual(again.ToArray()), "Stable DXV1 round trip with negative coordinates");
        CompareVoxelFaces(restored);
        saved.Position = 0;
        Throws<InvalidDataException>(() => VoxelWorld.Load(saved, 1), "Bound the decompressed chunk count");
        var bytes = saved.ToArray();
        Throws<EndOfStreamException>(() => VoxelWorld.Load(new MemoryStream(bytes[..^1])), "Truncated world");
        bytes[^2] = bytes[^1] = 0;
        Throws<InvalidDataException>(() => VoxelWorld.Load(new MemoryStream(bytes)), "Reject a zero-length voxel run");
    }

    private static void CompareVoxelFaces(VoxelWorld world)
    {
        // Compare greedy surface area, direction and color to a per-cell reference over the random test volume.
        var expected = new Dictionary<(Vector3, UiColor), int>();
        var actual = new Dictionary<(Vector3, UiColor), int>();
        VoxelCoord[] offsets = [new(-1, 0, 0), new(1, 0, 0), new(0, -1, 0), new(0, 1, 0), new(0, 0, -1), new(0, 0, 1)];
        for (int z = -7; z < 17; z++)
            for (int y = -4; y < 18; y++)
                for (int x = -18; x < 19; x++)
                {
                    var p = new VoxelCoord(x, y, z);
                    if (world[p] == 0) continue;
                    var mat = world.Palette[world[p] - 1];
                    foreach (var n in offsets)
                    {
                        if (world[p + n] != 0) continue;
                        var key = (n.Origin, n.Y > 0 ? mat.Top : n.Y < 0 ? mat.Bottom : mat.Side);
                        expected[key] = expected.GetValueOrDefault(key) + 1;
                    }
                }
        for (int z = -1; z <= 1; z++)
            for (int y = -1; y <= 1; y++)
                for (int x = -2; x <= 1; x++)
                {
                    if (world.GetMesh(new(x, y, z)).Geometry is not { } g) continue;
                    var v = g.Vertices;
                    for (int i = 0; i < v.Length; i += 4)
                    {
                        var cross = Vector3.Cross(v[i + 1].Position - v[i].Position, v[i + 3].Position - v[i].Position);
                        var key = (v[i].Normal, v[i].Color);
                        actual[key] = actual.GetValueOrDefault(key) + (int)Vector3.Dot(cross, v[i].Normal);
                    }
                }
        Check(expected.Count == actual.Count && expected.All(p => actual[p.Key] == p.Value),
            "Every material and face direction matches a cell-by-cell reference");
    }
}
