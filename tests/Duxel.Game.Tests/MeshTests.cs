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
        var map = light.SunShadows(Vector3.Zero, 24);
        Check(map.Enabled && map.Resolution == 1024 && Matrix4x4.Invert(map.ViewProjection, out _),
            "Directional map has an invertible light camera");
        Throws<ArgumentException>(() => light.SunShadows(default, 12, resolution: 384), "Reject non-power-of-two shadow map");
        Throws<ArgumentException>(() => light.SunShadows(default, 0), "Reject zero shadow extent");
        Throws<ArgumentException>(() => new UiMeshBatch(box, view with { ShadowMap = map with { ViewProjection = default } }, [instance]),
            "Reject singular light camera");
        Throws<ArgumentException>(() => new UiMeshBatch(box, view with { PointLight = new(default, 0, Vector3.One, 1) }, [instance]),
            "Reject an active point light with no range");
        Throws<ArgumentException>(() => new UiMeshBatch(box, view with { PostEffects = new(0, 0, float.NaN, 0) }, [instance]),
            "Reject a non-finite post effect");
        var casters = new MeshBatch();
        casters.Begin(cam, light with { ShadowMap = map });
        var offscreen = Matrix4x4.CreateTranslation(-8, 1, 0);
        Check(!cam.Visible(box.Minimum, box.Maximum, offscreen) && casters.Visible(box.Minimum, box.Maximum, offscreen),
            "Keep off-camera shadow casters inside the light volume");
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
        MeshGroupTests(box, skin, cam, light);
        MeshOrderTests(box, viewport);
        MeshCasterTests(box, viewport);
        MeshCellTests(box);
        FrameStreamTests(skin, view, viewport);
    }

    // Open country on the right. On the left a red lamp shines from the viewer, and no sky is visible.
    private static UiLightGrid TestCells()
    {
        var grid = new UiLightGrid(new(.5f, 32, 32, 32));
        grid.Follow(0, default, new UiCellBox3D[3]);
        grid.Fill(0, grid.Window(0), new(default, 1, default, 1));
        grid.Fill(0, new(new(-16, -16, -16), new(14, 32, 32)), new(new(1, .2f, .1f), 1, Vector3.UnitZ, 0));
        return grid;
    }

    private static void MeshCellTests(UiMeshGeometry box)
    {
        using var grid = TestCells();
        using var other = TestCells();
        var camera = Camera3D.Orthographic(new(0, 0, 32, 32), new(-1.6f, 0, 5), new(-1.6f, 0, 0), .5f);
        var light = new Lighting3D(Vector3.UnitZ, Vector3.One);
        var surface = new UiOffscreenSurface(32, 32) { LightGrid = new(other) { Strength = 0 } };
        var kept = surface.LightGrid;
        var batch = new MeshBatch();
        (int Red, int Blue) Paint(Lighting3D lighting)
        {
            surface.Clear(default);
            batch.Begin(camera, lighting);
            batch.Draw(box, Matrix4x4.CreateScale(4), new(Vector4.One));
            batch.End(surface, 0);
            var pixel = surface.RgbaPixels.Slice((16 * 32 + 16) * 4, 4);
            return (pixel[0], pixel[2]);
        }
        var plain = Paint(light);
        var room = Paint(light with { LightGrid = new(grid) });
        Check(plain.Red == plain.Blue && room.Red > room.Blue * 4 && surface.LightGrid == kept, $"An offscreen batch uses its own light grid only {room}");
        batch.Begin(camera, light with { LightGrid = new(grid) });
        batch.Draw(box, Matrix4x4.CreateScale(4), new(Vector4.One));
        batch.EndDepth(surface);
        Check(surface.LightGrid == kept, "A depth pass reads no light");
        grid.Dispose();
        batch.Begin(camera, light with { LightGrid = new(grid) });
        batch.Draw(box, Matrix4x4.CreateScale(4), new(Vector4.One));
        Throws<ObjectDisposedException>(() => batch.End(surface, 0), "Reject a disposed light grid");
        Check(surface.LightGrid == kept, "A failed batch gives the surface back");
    }

    private static void MeshGroupTests(UiMeshGeometry box, UiMeshGeometry skin, Camera3D cam, Lighting3D light)
    {
        var plain = new Material3D(Vector4.One);
        Matrix4x4[] pose = [Matrix4x4.Identity, Matrix4x4.Identity], same = [.. pose];
        // Each entry differs from the first in one field of the group key.
        (UiMeshGeometry Mesh, Material3D Material, Matrix4x4[]? Pose)[] kinds =
        [
            (box, plain, null), (TestQuad(), plain, null), (box, plain with { Texture = new(7) }, null),
            (box, plain with { NormalTexture = new(7) }, null), (box, plain with { NormalScale = .5f }, null),
            (box, plain with { NormalScale = float.NaN }, null), (box, plain with { Faces = UiMeshFaces.Front }, null),
            (box, plain with { SurfaceIndex = 3 }, null), (skin, plain, pose), (skin, plain, same)
        ];
        var random = new Random(12);
        var batch = new MeshBatch();
        var context = Context();
        bool match = true;
        for (int frame = 0; frame < 30; frame++)
        {
            var expected = new List<(int Kind, List<float> Tags)>();
            using var drawn = Draw(context, ui =>
            {
                expected.Clear();
                batch.Begin(cam, light);
                int kind = 0;
                for (int i = 0; i < 100; i++)
                {
                    // Runs of one group, and frames that start with the last group of the previous frame.
                    if (i > 0 && random.Next(3) == 0) kind = random.Next(kinds.Length);
                    else if (i == 0) kind = frame % kinds.Length;
                    var (mesh, material, joints) = kinds[kind];
                    // Color and other per-instance values do not split a group.
                    float tag = i / 100f;
                    match &= batch.Draw(mesh, Matrix4x4.CreateTranslation(0, 1, 0), material with { Color = new(tag, 0, 0, 1) }, joints);
                    int group = expected.FindIndex(e => e.Kind == kind);
                    if (group < 0)
                    {
                        group = expected.Count;
                        expected.Add((kind, []));
                    }
                    expected[group].Tags.Add(tag);
                }
                batch.End(ui, "groups");
            });
            var actual = drawn.DrawLists.SelectMany(list => list.Commands).Select(c => c.UserData).OfType<UiMeshBatch>().ToArray();
            match &= actual.Length == expected.Count && batch.DrawCalls == expected.Count;
            for (int i = 0; match && i < actual.Length; i++)
            {
                var tags = new List<float>();
                foreach (ref readonly var instance in actual[i].Instances) tags.Add(instance.Tint.X);
                match &= ReferenceEquals(actual[i].Geometry, kinds[expected[i].Kind].Mesh)
                    && actual[i].Texture == kinds[expected[i].Kind].Material.Texture && tags.SequenceEqual(expected[i].Tags);
            }
        }
        Check(match, "Repeated and interleaved draws keep first-use group order and their own instances in every frame");
    }

    private static void MeshOrderTests(UiMeshGeometry box, UiRect viewport)
    {
        var random = new Random(3);
        var batch = new MeshBatch { NearestFirst = true };
        var context = Context();
        var camera = Camera3D.Perspective(viewport, new(0, 0, 50), default, near: 1, far: 100);
        bool match = true;
        for (int frame = 0; frame < 20; frame++)
        {
            // Two objects of every shape. The nearer one decides. Two shapes lie at the same distance.
            var shapes = Enumerable.Range(0, 24).Select(i => (Mesh: new UiMeshGeometry(box.Vertices, box.Indices),
                Near: i % 6 == 5 ? 0f : random.Next(-40, 40), Holes: random.Next(3) == 0)).ToArray();
            int blended = frame % 2 == 0 ? random.Next(8, 24) : shapes.Length;
            using var drawn = Draw(context, ui =>
            {
                batch.Begin(camera, new(Vector3.UnitY, Vector3.One));
                for (int pass = 0; pass < 2; pass++)
                    for (int i = 0; i < shapes.Length; i++)
                    {
                        var material = new Material3D(Vector4.One, shapes[i].Holes ? new(7) : default,
                            Shader: i == blended ? UiMeshShader.Shadow : UiMeshShader.Lit);
                        batch.Draw(shapes[i].Mesh, Matrix4x4.CreateTranslation(0, 0, shapes[i].Near - 5 * pass), material);
                    }
                batch.End(ui, "order");
            });
            var expected = shapes.Take(blended).OrderBy(s => s.Holes).ThenByDescending(s => s.Near).Concat(shapes.Skip(blended));
            var actual = drawn.DrawLists.SelectMany(list => list.Commands).Select(c => c.UserData).OfType<UiMeshBatch>();
            match &= actual.Select(mesh => mesh.Geometry).SequenceEqual(expected.Select(s => s.Mesh));
        }
        Check(match, "On request, near surfaces come first, then those with holes, and everything after a projected shadow keeps its place");
    }

    private static void MeshCasterTests(UiMeshGeometry quad, UiRect viewport)
    {
        var random = new Random(8);
        float Next(float low, float high) => low + random.NextSingle() * (high - low);
        var box = new UiMeshGeometry([.. quad.Vertices.ToArray().SelectMany(v => new[] { v with { Position = v.Position - .5f * Vector3.UnitZ },
            v with { Position = v.Position + .5f * Vector3.UnitZ } })], [0, 2, 4, 1, 3, 5]);
        int shading = 0, lost = 0, skipped = 0, hidden = 0;
        for (int scene = 0; scene < 40; scene++)
        {
            var target = new Vector3(Next(-5, 5), 0, Next(-5, 5));
            var eye = target + new Vector3(Next(-12, 12), Next(2, 14), Next(-12, 12));
            var camera = scene % 4 == 0 ? Camera3D.Orthographic(viewport, eye, target, Next(4, 12), far: 60)
                : Camera3D.Perspective(viewport, eye, target, Next(.3f, 1.3f), far: 60);
            var light = new Lighting3D(new(Next(-1, 1), Next(.1f, 1), Next(-1, 1)), Vector3.One);
            var map = light.SunShadows(target, 30, resolution: 512);
            var batch = new MeshBatch();
            batch.Begin(camera, light with { ShadowMap = map });
            var worlds = Enumerable.Range(0, 150).Select(_ => Matrix4x4.CreateScale(Next(.2f, 3), Next(.2f, 6), Next(.2f, 3))
                * Matrix4x4.CreateFromYawPitchRoll(Next(0, 6), Next(0, 6), Next(0, 6))
                * Matrix4x4.CreateTranslation(target + new Vector3(Next(-20, 20), Next(-1, 8), Next(-20, 20)))).ToArray();
            var kept = worlds.Select(world => batch.Visible(box.Minimum, box.Maximum, world)).ToArray();
            var shades = new bool[worlds.Length];
            for (int i = 0; i < 400; i++)
            {
                var ray = camera.Ray(new(viewport.X + Next(0, viewport.Width), viewport.Y + Next(0, viewport.Height)));
                var point = ray.At(Next(.1f, 40));
                if (!camera.Project(point, out UiVector2 _)) continue;
                for (int j = 0; j < worlds.Length; j++)
                {
                    // The way from a visible point to the sun, in the space of the caster.
                    Matrix4x4.Invert(worlds[j], out var inverse);
                    var (start, step) = (Vector3.Transform(point, inverse), Vector3.TransformNormal(light.ToLight, inverse));
                    var (a, b) = ((new Vector3(-.5f) - start) / step, (new Vector3(.5f) - start) / step);
                    var (near, far) = (Vector3.Min(a, b), Vector3.Max(a, b));
                    float enter = MathF.Max(0, MathF.Max(near.X, MathF.Max(near.Y, near.Z))), leave = MathF.Min(far.X, MathF.Min(far.Y, far.Z));
                    if (enter > leave) continue;
                    var hit = Vector3.Transform(point + light.ToLight * enter, map.ViewProjection);
                    shades[j] |= MathF.Abs(hit.X) <= 1 && MathF.Abs(hit.Y) <= 1 && hit.Z is >= 0 and <= 1;
                }
            }
            for (int j = 0; j < worlds.Length; j++)
            {
                if (shades[j]) shading++;
                if (shades[j] && !kept[j]) lost++;
                if (camera.Visible(box.Minimum, box.Maximum, worlds[j])) continue;
                var corners = box.Vertices.ToArray().Select(v => Vector3.Transform(Vector3.Transform(v.Position, worlds[j]), map.ViewProjection)).ToArray();
                if (corners.Max(c => c.X) < -1 || corners.Min(c => c.X) > 1 || corners.Max(c => c.Y) < -1 || corners.Min(c => c.Y) > 1) continue;
                hidden++;
                if (!kept[j]) skipped++;
            }
        }
        Check(lost == 0 && shading > 1000 && skipped > hidden / 3,
            $"Every caster that shades something in view is kept ({shading}), others outside the view are skipped ({skipped} of {hidden})");
    }

    private static void FrameStreamTests(UiMeshGeometry skin, UiMeshView view, UiRect viewport)
    {
        var context = Context();
        var source = new UiMeshInstance[8];
        var joints = new[] { Matrix4x4.Identity, Matrix4x4.Identity };
        UiDrawData Frame(int count, int position, bool retain = false) => Draw(context, ui =>
        {
            var layer = new UiLayer3D(Matrix4x4.Identity) { Viewport = viewport, DepthScopeId = 1 };
            if (ui.BeginLayer(retain ? "persistent" : "flight", new(false, 1, default)
                { Scene3D = layer, ContentVersion = retain ? 1 : null }))
            {
                Array.Fill(source, new(Matrix4x4.CreateTranslation(position, 0, 0), Vector4.One));
                joints[1] = Matrix4x4.CreateTranslation(0, position, 0);
                ui.SubmitMesh(skin, view, source.AsSpan(0, count), joints: joints);
                Array.Clear(source);
                joints[1] = default;
            }
            ui.EndLayer();
        });
        static UiMeshBatch Read(UiDrawData frame) => frame.DrawLists.SelectMany(list => list.Commands)
            .Select(c => c.UserData).OfType<UiMeshBatch>().Single();
        static bool Contains(UiDrawData frame, int count, int position)
        {
            var mesh = Read(frame);
            return mesh.Instances.Length == count && mesh.Instances[^1].World.M41 == position
                && mesh.Joints.Length == 2 && mesh.Joints[1].M42 == position;
        }

        var pending = Frame(8, 1);
        using var copy = pending.ScaleClipRects(new(1, 1));
        using var next = Frame(4, 2);
        Check(Contains(pending, 8, 1) && Contains(next, 4, 2), "Frame inputs can change while two mesh frames are in flight");
        var reusable = Read(pending);
        pending.Dispose();
        using var shortFrame = Frame(1, 3);
        Check(ReferenceEquals(reusable, Read(shortFrame)) && Contains(shortFrame, 1, 3)
            && Contains(copy, 8, 1) && Contains(next, 4, 2), "Recycle only retired mesh capacity and detach scaled copies");
        using (var first = Frame(5, 4, true))
            Check(Contains(first, 5, 4), "Retained mesh captured");
        using var other = Frame(2, 8);
        using var retained = Frame(1, 11, true);
        Check(Contains(retained, 5, 4) && Contains(other, 2, 8), "Retained layer outlives the submitting frame");

        var buffer = new UiMeshInstanceBuffer();
        using (var noLayer = Draw(context, ui =>
        {
            buffer.Add(new(Matrix4x4.Identity, Vector4.One));
            Throws<InvalidOperationException>(() => ui.SubmitMeshBuffer(skin, view, buffer, joints: joints),
                "Require a depth-writing viewport before taking the producer's storage");
            Check(buffer.Count == 1, "A missing mesh layer leaves the buffer intact");
            buffer.Clear();
        })) { }
        UiDrawData Transfer(int count, int position, bool cache = false) => Draw(context, ui =>
        {
            if (ui.BeginLayer("transfer", new(false, 1, default)
                { Scene3D = new(Matrix4x4.Identity) { Viewport = viewport, DepthScopeId = 1 }, ContentVersion = cache ? 2 : null }))
            {
                for (int i = 0; i < count; i++)
                    buffer.Add(new(Matrix4x4.CreateTranslation(position, i, 0), Vector4.One));
                if (position == 7)
                {
                    Throws<ArgumentException>(() => ui.SubmitMeshBuffer(skin, view, buffer), "Validate before transferring storage");
                    Check(buffer.Count == count, "Failed submission preserves the producer's instances");
                }
                joints[1] = Matrix4x4.CreateTranslation(0, position, 0);
                ui.SubmitMeshBuffer(skin, view, buffer, joints: joints);
                Check(buffer.Count == 0, "Consumed instance buffer is immediately writable");
                joints[1] = default;
            }
            ui.EndLayer();
        });
        var firstTransfer = Transfer(513, 7);
        using var detached = firstTransfer.ScaleClipRects(new(1, 1));
        using var secondTransfer = Transfer(3, 9);
        Check(Contains(firstTransfer, 513, 7) && Contains(secondTransfer, 3, 9),
            "Overlapping transfers preserve both mesh groups");
        firstTransfer.Dispose();
        using var spanAgain = Frame(2, 13);
        Check(Contains(spanAgain, 2, 13) && Contains(detached, 513, 7),
            "Reusing a batch for a span clears the transferred count and preserves detached snapshots");
        using (var saved = Transfer(6, 12, true))
            Check(Contains(saved, 6, 12), "Transferred group snapshots into retained storage");
        buffer.Add(new(Matrix4x4.Identity, Vector4.One));
        using var replay = Transfer(1, 14, true);
        Check(Contains(replay, 6, 12) && buffer.Count == 1, "Retained replay does not consume later writes");
        buffer.Clear();
    }
}
