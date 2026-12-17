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