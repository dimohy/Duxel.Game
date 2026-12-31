using System.Numerics;
using Duxel.Core;
using Duxel.Game;

internal static partial class Program
{
    private static void MeshRayTests()
    {
        var scene = new MeshRayScene();
        UiMeshGeometry BoxFace(bool skin)
        {
            Vector4 weights = skin ? new(.75f, .25f, 0, 0) : default;
            UiMeshVertex Vertex(float x, float y) => new(new(x, y, 0), Vector3.UnitZ, default, default, 256, weights);
            return new([Vertex(-1, -1), Vertex(1, -1), Vertex(1, 1), Vertex(-1, 1)], [0, 1, 2, 2, 3, 0]);
        }
        var rigid = BoxFace(false);
        var skinned = BoxFace(true);
        var down = new Ray3D(new(.31f, .41f, 8), -Vector3.UnitZ);
        var direct = new MeshRayScene();
        Vector3[] points = [new(-1, -1, 0), new(1, -1, 0), new(1, 1, 0), new(-1, 1, 0)];
        int[] corners = [0, 1, 2, 2, 3, 0];
        Throws<InvalidOperationException>(() => direct.AddTriangles(1, points, corners), "Direct submission needs Begin.");
        for (int frame = 0; frame < 2; frame++)
        {
            direct.Begin();
            Throws<ArgumentOutOfRangeException>(() => direct.AddTriangles(1, points, [1, 2, -1]), "Reject negative vertex.");
            Throws<ArgumentException>(() => direct.AddTriangles(1, points, [0, 1]), "Reject partial triangle.");
            Throws<ArgumentException>(() => direct.AddTriangles(1, [new(float.NaN)], [0, 0, 0]), "Reject invalid vertex.");
            direct.AddTriangles(7, points, corners);
            for (int v = 0; v < points.Length; v++) points[v].Z++;
            direct.End();
            Check(direct.Triangles == 2 && direct.Intersect(down, 0, 10, out var at) &&
                at.Part == 7 && at.FirstIndex == 3 && at.Distance == 8 - frame,
                "Direct submission copies positions, keeps face IDs and refits after animation.");
        }
        var layer = new MeshRayScene();
        for (int frame = 0; frame < 2; frame++)
        {
            direct.Begin();
            Throws<InvalidOperationException>(() => direct.AddTriangles(points, corners, [new(3, 3, 3, layer)]),
                "Submitting to a closed layer is invalid.");
            layer.Begin();
            Throws<InvalidOperationException>(() => direct.AddTriangles(points, corners, [new(3, 3, 3, direct)]),
                "Layer cannot be its own shadow scene.");
            Throws<ArgumentOutOfRangeException>(() => direct.AddTriangles(points, corners, [new(0, 0, 3, layer), new(3, 3, 6)]),
                "Validate every range before copying to any layer.");
            Throws<ArgumentOutOfRangeException>(() => direct.AddTriangles(points, [0, 1, 2, 2, 3, 4], [new(0, 0, 3, layer), new(3, 3, 3)]),
                "Reject an invalid vertex in the second group.");
            Check(layer.Triangles == 0 && direct.Triangles == 0, "A rejected group cannot leave a partial frame.");
            direct.AddTriangles(points, corners, [new(8, 0, 3), new(42, 3, 3, layer)]);
            for (int v = 0; v < points.Length; v++) points[v].Z++;
            direct.End(rebuild: false, deferCpuTree: true);
            layer.End(rebuild: false, deferCpuTree: true);
            int matches = 0;
            Parallel.For(0, 128, _ =>
            {
                if (direct.Intersect(down, 0, 10, out var rayHit) && rayHit.Distance == 6 - frame)
                    Interlocked.Increment(ref matches);
            });
            Check(matches == 128, "Concurrent first CPU queries see a complete deferred tree.");
            Check(direct.Triangles == 2 && layer.Triangles == 1 &&
                direct.Intersect(down, 0, 10, out var whole) && layer.Intersect(down, 0, 10, out var one) &&
                whole == one && one.Part == 42 && one.FirstIndex == 0 && one.Distance == 6 - frame,
                "Shared submission preserves the local triangle index, hit and copied positions.");
        }
        direct.Begin();
        direct.AddTriangles(9, points, corners.AsSpan(0, 3));
        direct.End(rebuild: false, deferCpuTree: true);
        direct.Begin();
        direct.AddTriangles(12, points, corners);
        direct.End(rebuild: false, deferCpuTree: true);
        Check(direct.Intersect(down, 0, 10, out var resized) && resized.Part == 12 && resized.Distance == 4,
            "A skipped CPU frame with different topology invalidates the old tree.");
        direct.Begin();
        direct.End(rebuild: false, deferCpuTree: true);
        Check(!direct.Occluded(down, 0, 10), "An empty submission has no deferred hits.");
        for (int j = 0; j < 2; ++j)
        {
            scene.Begin();
            for (int i = 0; i < 80; ++i)
                scene.Add(i, rigid, Matrix4x4.CreateTranslation((i - 40) * (j == 0 ? 3 : -3), 0, -1));
            scene.Add(80, skinned, Matrix4x4.Identity, [Matrix4x4.Identity, Matrix4x4.CreateTranslation(0, 0, j * 4 + 8)]);
            Throws<InvalidOperationException>(() => scene.Occluded(down, 0, 10), "An unfinished tree cannot be queried.");
            scene.End();
            Check(scene.Triangles == 162 && scene.Intersect(down, .001f, 10, out var hit) &&
                hit.Part == 80 && hit.Distance == 6 - j && hit.Normal == Vector3.UnitZ,
                "Posed triangle is closest before and after tree refit.");
            Check(scene.Intersect(down, .001f, 10, out var through, h => h.Part != 80) &&
                through.Part == 40 && through.Distance == 9, "Ray sees through a rejected hit.");
            Check(scene.Occluded(down, .01f, 8) && !scene.Occluded(down, .01f, 8, h => h.Part != 80) &&
                !scene.Occluded(down, 0, 4) && !scene.Occluded(down with { Direction = Vector3.UnitX }, 0, 1000),
                "Segment bounds, parallel rays and cutouts.");
            bool ok = true;
            Parallel.For(0, 80, i =>
            {
                var ray = down with { Origin = new Vector3((i - 40) * (j == 0 ? 3 : -3), .1f, 8) };
                if (!scene.Intersect(ray, 7, 10, out var result) || result.Part != i) ok = false;
            });
            Check(ok, "Concurrent rays reached original part IDs.");
        }
        scene.Begin();
        scene.End();
        Check(!scene.Occluded(down, 0, float.PositiveInfinity), "Removing casters clears the tree.");
        Throws<ArgumentException>(() => scene.Occluded(default, 0, 3), "Zero-length direction.");
    }
}
