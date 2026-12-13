using System.Numerics;
using Duxel.Core;
using Duxel.Game;

internal static partial class Program
{
    private static UiMeshGeometry TestQuad(bool skin = false)
    {
        UiMeshVertex Vertex(float x, float y) => new(new(x, y, 0), Vector3.UnitZ, new(x + .5f, .5f - y),
            new(255, 255, 255), 0x00000100, skin ? new(.25f, .75f, 0, 0) : default);
        return new([Vertex(-.5f, -.5f), Vertex(.5f, -.5f), Vertex(.5f, .5f), Vertex(-.5f, .5f)],
            [0u, 1u, 2u, 2u, 3u, 0u]);
    }

    private static void MeshTests()
    {
        var viewport = new UiRect(80, 40, 800, 600);
        var cam = Camera3D.Perspective(viewport, new(0, 1, 5), new(0, 1, 0), near: .2f, far: 20);
        var center = new Vector3(0, 1, 0);
        Check(cam.Project(center, out var screen) && Vector2.Distance(new(screen.X, screen.Y), new(480, 340)) < .001f,
            "Perspective maps the aim point into an offset viewport");
        var aim = new Vector3(1, 2, 0);
        Check(cam.Project(aim, out screen) && screen.Y < 340 &&
            cam.Ray(screen).Intersect(new(Vector3.UnitZ, 0), out var picked) && Vector3.Distance(aim, picked) < .001f,
            "Perspective picking ray returns the requested position");
        Check(!cam.Project(new(0, 0, 10), out _) && !cam.Ray(new(480, 340)).Intersect(new(Vector3.UnitY, -2), out _),
            "Picking rejects points behind the eye and parallel planes");
        var box = TestQuad();
        Check(cam.Visible(box.Minimum, box.Maximum, Matrix4x4.CreateTranslation(center))
            && cam.Visible(box.Minimum, box.Maximum, Matrix4x4.CreateScale(80) * Matrix4x4.CreateTranslation(12, 0, 0)),
            "Frustum keeps intersecting bounds including an off-screen center");
        foreach (var p in new Vector3[] { new(-20, 0, 0), new(20, 0, 0), new(0, 20, 0), new(0, -20, 0), new(0, 1, 4.9f), new(0, 1, -16) })
            Check(!cam.Visible(box.Minimum, box.Maximum, Matrix4x4.CreateTranslation(p)), $"Cull exterior plane {p}");
        var light = Lighting3D.Daylight;
        var shadow = Vector3.Transform(new(2, 8, 1), light.ShadowPlane(1.5f));
        Check(MathF.Abs(shadow.Y - 1.5f) < .0001f &&
            Vector3.Cross(shadow - new Vector3(2, 8, 1), light.ToLight).Length() < .0001f, "Shadow follows the light onto a raised plane");
        var rigid = box.Vertices.ToArray();
        var geometry = new UiMeshGeometry(rigid, box.Indices);
        rigid[0] = default;
        Check(geometry.Vertices[0] == box.Vertices[0], "Immutable vertex snapshot");
        Throws<ArgumentOutOfRangeException>(() => new UiMeshGeometry(box.Vertices, [0, 1, 4]), "Reject out-of-range index");
        Throws<ArgumentException>(() => new UiMeshGeometry(rigid, box.Indices), "Reject zero normal");
        rigid[0] = box.Vertices[0] with { Weights = new(.3f) };
        Throws<ArgumentException>(() => new UiMeshGeometry(rigid, box.Indices), "Reject non-unit skinning weights");
        var skin = TestQuad(true);
        var view = new UiMeshView(cam.ViewProjection, cam.Eye, .5f, light.ToLight, .6f, Vector3.One, 0, default, 0);
        var instance = new UiMeshInstance(Matrix4x4.Identity, Vector4.One);
        Throws<ArgumentException>(() => new UiMeshBatch(skin, view, [instance], joints: [Matrix4x4.Identity]), "Reject missing joints");
        Throws<ArgumentException>(() => new UiMeshBatch(box, view, [instance with { Roughness = float.NaN }]), "Reject invalid material");
        var joints = new[] { Matrix4x4.Identity, Matrix4x4.CreateTranslation(0, 1, 0) };
        var batch = new UiMeshBatch(skin, view, [instance], joints: joints);
        joints[1] = default;
        Check(skin.RequiredJoints == 2 && batch.Joints[1].M42 == 1, "Pose snapshot survives animation of the next frame");
        var renderer = new MeshBatch();
        renderer.Begin(cam, light);
        renderer.Draw(box, Matrix4x4.Identity, new(Vector4.One));
        renderer.Draw(box, Matrix4x4.CreateTranslation(100, 0, 0), new(Vector4.One));
        Check(renderer.Submitted == 1 && renderer.Culled == 1 && renderer.Triangles == 2, "Batch culls before allocating GPU records");
    }
}
