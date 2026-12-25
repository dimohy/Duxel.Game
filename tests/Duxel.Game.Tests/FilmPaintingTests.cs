using Duxel.Core;
using Duxel.Game;
using System.Numerics;

internal static partial class Program
{
    private static void FilmPaintingTests()
    {
        var builder = new FilmMeshBuilder { Material = FilmMaterial.Fabric, Joint = 0, Follow = 1 };
        builder.Patch(6, 8, (u, v) => new(u - .5f, v - .5f, 0), 0xcd2941, weight: v => v, closed: false);
        var cloth = builder.Build();
        Check(cloth.RequiredJoints == 2 && cloth.Vertices.Length == 63 && cloth.Indices.Length == 288 &&
            cloth.Vertices[0].Weights.X == 1 && cloth.Vertices[^1].Weights.Y == 1, "Open two-joint cloth");
        builder.Clear();
        builder.Material = FilmMaterial.Hair;
        builder.Sweep(v => new(0, .42f * v, v), _ => new(.05f), 0x836140, 8, 6);
        var hair = builder.Build();
        Check(hair.Vertices[0].Position == hair.Vertices[6].Position && hair.Vertices[0].Normal == hair.Vertices[6].Normal &&
            hair.Vertices[0].UV.X + 1 == hair.Vertices[6].UV.X, "Seam has matching normals and distinct endpoints");
        Throws<ArgumentException>(() => builder.Sweep(_ => Vector3.Zero, _ => new(.5f), 0), "Reject stationary spine");
        Check(builder.TriangleCount == 96 && builder.Build().Vertices.Length == 63, "No partial mesh after invalid sweep");

        var sheet = new UiOffscreenSurface(12, 6);
        var cut = new FilmCanvas(sheet);
        var paper = new UiColor(240, 240, 240);
        var ink = new UiColor(20, 45, 66);
        sheet.Clear(paper);
        cut.Cutout([new(-4, 1), new(3.5f, 1), new(3.5f, 4), new(-4, 4)], ink, .25f);
        Check(sheet.Colors[12] == ink && sheet.Colors[15] != ink && sheet.Colors[15] != paper &&
            sheet.Depth[15] == .25f && sheet.Depth[16] == 1, "Clipped cutout writes depth through the half-pixel boundary");
        cut.Cutout([new(2, 2), new(16, 2), new(16, 3), new(2, 3)], paper, null);
        Check(sheet.Colors[26] == paper && sheet.Depth[26] == .25f && sheet.Depth[35] == 1,
            "Ink preserves the underlying depth across the right edge");
        cut.Cutout([new(2, 1), new(4, 1), new(4, 4), new(2, 4)], ink, 0);
        new UiRelief().Shade(sheet, new(5, 0), .5f, 0);
        Check(sheet.Colors[19] != paper && sheet.Colors[21] == paper && sheet.Depth[19] == 1,
            "The visible cutout projects a shadow without changing the receiver depth");
        Throws<ArgumentOutOfRangeException>(() => cut.Cutout([], ink, float.NaN), "Reject invalid sheet depth");
        Throws<ArgumentOutOfRangeException>(() => cut.Cutout([], ink, 0, 0), "Reject zero scan samples");
        Throws<ArgumentException>(() => cut.Cutout([new(float.NaN, 0), new(1, 1), new(2, 1)], ink, 0),
            "Reject non-finite cutout coordinates");

        var target = new UiOffscreenSurface(128, 128);
        var g = new FilmCanvas(target);
        var camera = Camera3D.Orthographic(new(-12, 14, 128, 96), new(0, 0, 4), default, 2);
        var painter = new FilmPainter();
        var light = new Lighting3D(Vector3.UnitZ, Vector3.One);
        var mesh = new FilmMeshBuilder();
        mesh.Patch(6, 8, (u, v) => new(u - .5f, v - .5f, -1.5f), 0xffaa11, closed: false);
        // A receiver outside the light's far plane must not be shadowed by the cleared depth of 1.
        var sun = light.SunShadows(Vector3.Zero, 1, 1, 128);
        painter.Draw(g, mesh.Build(), camera, light with { ShadowMap = sun }, 0, shader: Visibility);
        Check(target.Colors[62 * 128 + 52] == new UiColor(255, 255, 255) && target.Colors[1] == default,
            "No dark wedge beyond sun depth range");
        static Vector4 Visibility(in UiMeshFragment f, in UiMeshView v, float visibility) => new(new Vector3(visibility), 1);

        Throws<ArgumentException>(() => painter.Draw(g, cloth, camera, light with { LightGrid = new(TestCells()) }, 0),
            "A painter has no light grid");

        var joints = new[] { Matrix4x4.Identity, Matrix4x4.CreateTranslation(.18f, 0, 0) };
        target.Clear(default);
        painter.Draw(g, cloth, camera, light, .52, joints: joints);
        var before = target.View.Snapshot();
        var warm = light with { PointLight = new(new(.1f, .25f, .23f), 1.4f, new(1, .52f, .21f), 1.8f) };
        target.Clear(default);
        painter.Draw(g, cloth, camera, warm, .52, joints: joints);
        Check(!before.RgbaPixels.AsSpan().SequenceEqual(target.RgbaPixels) &&
            target.Depth[62 * 128 + 52] < 1, "Local light affects fabric and resolves nearest depth");
        target.Clear(default);
        painter.Draw(g, cloth, camera, light, .52, joints: joints);
        Check(before.RgbaPixels.AsSpan().SequenceEqual(target.RgbaPixels), "Seeking back has no lighting residue");

        var layer = new UiOffscreenSurface(4, 2);
        layer.Colors[2] = new(255, 0, 0);
        layer.Depth[2] = .32f;
        target.Clear(default);
        g.DrawLayer(layer, -1, 0, true);
        Check(target.Colors[0] == new UiColor(255, 0, 0, 64) && target.Depth[0] == .32f &&
            target.Colors[1] == default, "Four-sample resolve has no black fringe at the clipped edge");
        g.Brush(new(10, 63), new(63, 24), new(115, 63), new(new(230, 80, 2), new(125, 189, 75), 8, 1, .51f));
        var pixels = target.Colors.ToArray();
        int SpanAt(int x) => Enumerable.Range(0, 128).Count(y => pixels[128 * y + x] != default);
        Check(SpanAt(12) > SpanAt(110) && SpanAt(62) > 0, "Curved directional mark narrows toward the tip");
        Throws<ArgumentOutOfRangeException>(() => g.Brush(default, default, default, new(default, default, float.NaN)),
            "Invalid brush width rejected");
    }
}
