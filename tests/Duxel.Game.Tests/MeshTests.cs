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
        MeshFrustumTests(viewport);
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
        WaterLayerTests(box);
        WaterDisturbanceTests();
        EnvironmentFrameTests();
        PoseBatchTests();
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
                        if (i == blended && frame % 4 == 0)
                            material = Material3D.Water(new(24, 154, 195, 128), .7f, .2f);
                        batch.Draw(shapes[i].Mesh, Matrix4x4.CreateTranslation(0, 0, shapes[i].Near - 5 * pass), material);
                    }
                batch.End(ui, "order");
            });
            var expected = shapes.Take(blended).OrderBy(s => s.Holes).ThenByDescending(s => s.Near).Concat(shapes.Skip(blended));
            // The second pass cannot reuse any group across the first water sheet.
            if (frame % 4 == 0) expected = expected.Concat(shapes);
            var actual = drawn.DrawLists.SelectMany(list => list.Commands).Select(c => c.UserData).OfType<UiMeshBatch>();
            match &= actual.Select(mesh => mesh.Geometry).SequenceEqual(expected.Select(s => s.Mesh));
        }
        Check(match, "On request, near surfaces come first, then those with holes, and water and shadows keep their submission order");
        var water = Material3D.Water(new(24, 154, 195, 128), .7f, .2f);
        Check(Material3D.SupportsWater == (Enum.GetName((UiMeshShader)4) == "Water")
            && water.Shader.ToString() == (Material3D.SupportsWater ? "Water" : "Shadow")
            && water.Roughness == .7f && water.Metallic == .2f && water.Color.W == 128f / 255,
            $"Water keeps the wave parameters and transparency on this runtime ({water.Shader})");
    }

    private static void WaterLayerTests(UiMeshGeometry box)
    {
        // Reusing a mesh must not put a later sheet in the first bucket, ahead of the
        // intervening surface. Consecutive instances of the same sheet still batch.
        var batch = new MeshBatch();
        var context = Context();
        var camera = Camera3D.Orthographic(new(0, 0, 32, 32), new(0, 0, 5), default, 2);
        var water = Material3D.Water(new(255, 0, 0, 128), .7f, .2f);
        var pane = TestQuad();
        var glass = Material3D.Solid(new(0, 255, 0, 128), UiMeshShader.Shadow);
        var front = Material3D.Water(new(0, 0, 255, 128), .5f, .3f);
        var light = new Lighting3D(Vector3.UnitY, Vector3.One, Intensity: 0);
        foreach (bool sort in new[] { false, true })
        {
            batch.NearestFirst = sort;
            using var frame = Draw(context, ui =>
            {
                batch.Begin(camera, light);
                batch.Draw(box, Matrix4x4.Identity, water);
                batch.Draw(box, Matrix4x4.CreateTranslation(1, 0, 0), water);
                batch.Draw(pane, Matrix4x4.CreateTranslation(0, 0, 1), glass);
                batch.Draw(box, Matrix4x4.CreateTranslation(0, 0, 2), front);
                batch.End(ui, "water-order");
            });
            var draws = frame.DrawLists.SelectMany(list => list.Commands).Select(c => c.UserData).OfType<UiMeshBatch>().ToArray();
            Check(draws.Length == 3 && draws[0].Instances.Length == 2 && draws[1].Geometry == pane &&
                draws[2].Geometry == box && draws[2].Instances.Length == 1 && draws[2].Instances[0].World.M43 == 2,
                $"Water stays on each side of the glass (nearest first: {sort})");
        }

        var reflected = Material3D.ReflectiveWater(new(255, 0, 0, 128), .6f, .2f, new(271));
        using (var frame = Draw(context, ui =>
        {
            batch.Begin(camera, light);
            batch.Draw(pane, Matrix4x4.Identity, glass);
            batch.Draw(box, Matrix4x4.CreateTranslation(0, 0, 1), reflected);
            batch.Draw(pane, Matrix4x4.CreateTranslation(0, 0, 2), glass);
            batch.End(ui, "reflected-water-order");
        }))
        {
            var draws = frame.DrawLists.SelectMany(list => list.Commands).Select(c => c.UserData).OfType<UiMeshBatch>().ToArray();
            Check(draws.Length == 3 && draws[1].Geometry == box &&
                draws[1].Instances[0].Shader == reflected.Shader && (!Material3D.SupportsReflectiveWater || draws[1].Texture.Value == 271),
                "Reflected water stays between glass submissions");
        }

        var bed = new UiTextureId(272);
        var refracted = Material3D.RefractiveWater(new(48, 135, 186, 128), .7f, .2f, bed);
        bool supported = Material3D.SupportsRefractiveWater;
        Check(supported == (Enum.GetName((UiMeshShader)6) == "RefractiveWater" && Material3D.SupportsWaterHeight)
            && refracted.Shader.ToString() == (supported ? "RefractiveWater" : "Shadow")
            && refracted.Texture == (supported ? bed : default),
            $"The running Core selects the submerged view or the still sheet ({refracted.Shader})");
        if (supported)
            Throws<ArgumentException>(() => Material3D.RefractiveWater(default, .7f, .2f, default),
                "Refraction requires a separate image of the submerged scene");
        using (var frame = Draw(context, ui =>
        {
            batch.Begin(camera, light);
            batch.Draw(pane, Matrix4x4.Identity, glass);
            batch.Draw(box, Matrix4x4.CreateTranslation(0, 0, 1), refracted);
            batch.Draw(pane, Matrix4x4.CreateTranslation(0, 0, 2), glass);
            batch.End(ui, "refractive-water-order");
        }))
        {
            var draws = frame.DrawLists.SelectMany(list => list.Commands).Select(c => c.UserData).OfType<UiMeshBatch>().ToArray();
            Check(draws.Length == 3 && draws[1].Geometry == box && draws[1].Texture == refracted.Texture &&
                draws[1].Instances[0] is { Roughness: .7f, Metallic: .2f, AlphaCutoff: 0 } instance &&
                instance.Shader == refracted.Shader && instance.Tint == refracted.Color,
                "The water geometry, strength, phase, texture and blend order reach the renderer");
        }
        Vector2 point = new(2.25f, -3.125f);
        bool sampled = water.TrySampleWater(point, out float level, out var normal);
        Check(sampled == Material3D.SupportsWaterHeight &&
            sampled == (typeof(UiMeshInstance).GetMethod("WaterHeight") != null && Material3D.SupportsWater) &&
            !glass.TrySampleWater(point, out _, out _), "Only water on a compatible Core exposes the shared waves");
        if (sampled)
        {
            var later = water with { Metallic = .22f };
            var calm = water with { Roughness = 0 };
            Check(water.TrySampleWater(point + new Vector2(32, -32), out float copy, out var repeated) &&
                copy == level && repeated == normal && later.TrySampleWater(point, out float next, out var tilt) &&
                level != next && tilt != normal && normal.Y > 0 && Math.Abs(normal.Length() - 1) < 1e-5f &&
                calm.TrySampleWater(point, out float flat, out var up) && flat == 0 && up == Vector3.UnitY,
                "The same point moves with phase, repeats across tiles and goes flat at zero strength");
            if (supported)
                Check(refracted.TrySampleWater(point, out float depth, out var slope) && depth == level && slope == normal,
                    "Buoyancy and refraction sample the identical open-water surface");
        }
        else Check(level == 0 && normal == Vector3.UnitY, "Older runtimes explicitly return a flat surface");

        // The flat sheet misses the orthographic view. A world-space crest can still reach it.
        using (var frame = Draw(context, ui =>
        {
            batch.Begin(camera, light);
            var bank = Matrix4x4.CreateScale(.01f) * Matrix4x4.CreateTranslation(0, 1.06f, 0);
            Check(!batch.Draw(pane, bank, water) && batch.Draw(pane, bank, refracted) == supported &&
                !batch.Draw(pane, bank * Matrix4x4.CreateTranslation(0, .25f, 0), refracted),
                "Culling reserves the wave height in world coordinates only for a displaced sheet");
            batch.End(ui, "water-crest-bound");
        }))
        {
            Check(frame.DrawLists.SelectMany(list => list.Commands).Count(c => c.UserData is UiMeshBatch) ==
                (supported ? 1 : 0), "Only a visible crest reaches the draw list");
        }

        var weather = new EnvironmentFrame3D(Vector3.UnitY, -Vector3.UnitY, Vector3.UnitY, new(.7f, 0),
            TimeSpan.FromSeconds(6.4), TimeSpan.FromSeconds(32), 32, -64);
        var depthMaterial = weather.RefractiveWater(new(48, 135, 186, 128), 1, bed);
        Check(depthMaterial == refracted && weather.WaterUv(point) == point,
            "The environment frame supplies one strength, phase and 32 metre tile origin");

        // With each layer half opaque, blue over green over red on black gives RGB (32,64,128).
        var image = new UiOffscreenSurface(32, 32);
        image.Clear(new(0, 0, 0));
        batch.Begin(camera, light);
        batch.Draw(box, Matrix4x4.Identity, water);
        batch.Draw(pane, Matrix4x4.CreateTranslation(0, 0, 1), glass);
        batch.Draw(box, Matrix4x4.CreateTranslation(0, 0, 2), front);
        batch.End(image, 0);
        var pixel = image.Colors[16 * 32 + 14].Rgba;
        Check((byte)pixel == 32 && (byte)(pixel >> 8) == 64 && (byte)(pixel >> 16) == 128,
            $"Water and glass blend in submission order offscreen ({pixel:X8})");
        image.Clear(default);
        batch.Begin(camera, light);
        batch.Draw(box, Matrix4x4.Identity, reflected);
        batch.Draw(box, Matrix4x4.CreateTranslation(0, 0, 1), water);
        batch.Draw(box, Matrix4x4.CreateTranslation(0, 0, 2), refracted);
        batch.EndDepth(image);
        Check(image.Depth.ToArray().All(d => d == 1) && batch.DrawCalls == 0,
            "Water stays out of the depth map without resolving a color texture");
        batch.Begin(camera, light);
        batch.Draw(box, Matrix4x4.Identity, water);
        batch.Draw(box, Matrix4x4.CreateTranslation(0, 0, 1), Material3D.Solid(new(255, 255, 255)));
        batch.Draw(box, Matrix4x4.CreateTranslation(0, 0, 2), reflected);
        batch.EndDepth(image);
        Check(image.Depth[16 * 32 + 16] < 1 && batch.DrawCalls == 1,
            "The opaque caster between two sheets remains in the depth map");
    }

    private static void WaterDisturbanceTests()
    {
        var tint = new UiColor(28, 148, 182, 163);
        var impulse = new WaterImpulse3D(new(6, -4), .08f, .82f, 0, 1.75f, 3);
        var wave = new WaterDisturbance3D([impulse]);
        var center = impulse.Center;
        Check(wave.Sample(center, out var slope) == impulse.Height && slope == Vector2.Zero &&
            wave.Sample(center + new Vector2(2, 0), out slope) == 0 && slope == Vector2.Zero,
            "The local crest starts level at its centre and vanishes with its slope outside the disturbed patch");
        var pulse = new WaterDisturbance3D([impulse with { Age = 1 }]);
        float spread = pulse.Sample(center + Vector2.UnitX * impulse.Speed, out slope);
        Check(spread > 0 && spread < impulse.Height && slope.LengthSquared() < 1e-9f &&
            pulse.Sample(center, out slope) == 0 && slope == Vector2.Zero,
            "The crest spreads out from its former position after the emitter leaves");
        var expired = new WaterDisturbance3D([impulse with { Age = impulse.Lifetime }]);
        Check(expired.IsEmpty && expired.Sample(center, out slope) == 0 && slope == Vector2.Zero,
            "The wake reaches zero at its lifetime");
        Throws<ArgumentOutOfRangeException>(() => new WaterDisturbance3D([impulse with { Radius = 0 }]),
            "A local displacement requires a positive width");
        Throws<ArgumentOutOfRangeException>(() => new WaterDisturbance3D([impulse with { Speed = float.NaN }]),
            "A local displacement requires a finite speed");
        var combined = new WaterDisturbance3D([impulse, impulse with { Age = .4f, Height = -.04f, Center = center + new Vector2(.5f, 0) }]);
        float worst = 0;
        for (int i = -25; i <= 25; i++)
        {
            var at = center + new Vector2(i / 23f, .085f);
            combined.Sample(at, out slope);
            float Partial(Vector2 axis) => (combined.Sample(at + axis / 1024, out _) -
                combined.Sample(at - axis / 1024, out _)) * 512;
            worst = Math.Max(worst, Vector2.Distance(slope, new(Partial(Vector2.UnitX), Partial(Vector2.UnitY))));
        }
        Check(worst < .00015f, $"Height and slope agree through overlapping positive and negative waves ({worst})");

        // Two adjacent strips of different lengths. The third is outside the field.
        var uvShift = new Vector2(16, 7);
        var by = new Vector2(3, -5);
        UiMeshVertex At(float x, float z) => new(new(x, 2, z), Vector3.UnitY, new Vector2(x, z) + uvShift, tint);
        var mesh = new UiMeshGeometry(
            [At(0,0),At(0,1),At(5,1),At(5,0), At(2,1),At(2,2),At(7,2),At(7,1), At(11,0),At(11,1),At(14,1),At(14,0)],
            [0,1,2,0,2,3, 4,5,6,4,6,7, 8,9,10,8,10,11]);
        Check(ReferenceEquals(expired.Deform(mesh, by), mesh) && ReferenceEquals(wave.Deform(mesh, new(25, 25)), mesh),
            "Expired and distant disturbances keep the original resident mesh");
        Throws<ArgumentOutOfRangeException>(() => wave.Deform(mesh, by, -1), "Water spacing must be positive");
        var changed = combined.Deform(mesh, by);
        Check(changed != mesh && mesh.Maximum.Y == 2 && changed.Maximum.Y > 2 && changed.Minimum.Y < 2 &&
            changed.Vertices[^1] == mesh.Vertices[^1] && changed.RequiredJoints == 0,
            "Only water under the wave is refined. The original stays immutable and distant vertices survive");
        var seam = changed.Vertices.ToArray().Where(v => v.Position.Z == 1 && v.Position.X >= 2 && v.Position.X <= 5)
            .GroupBy(v => v.Position.X).ToArray();
        Check(seam.Length == 25 && seam.All(g => g.Count() == 2 && g.First() == g.Last()),
            "Shared patch edges keep matching height, normals and continuous metre UVs");
        var neighbours = new UiMeshGeometry(
            [At(-9,-1),At(-9,0),At(8,0),At(8,-1), At(1,0),At(1,1),At(12,1),At(12,0)],
            [0,1,2,0,2,3, 4,5,6,4,6,7]);
        var wide = new WaterDisturbance3D([new(new(4, 0), .06f, 3, .1f, 1, 2)]);
        foreach (float spacing in new[] { .1f, .2f, .33f })
        {
            var edge = wide.Deform(neighbours, default, spacing).Vertices.ToArray()
                .Where(v => v.Position.Z == 0 && v.Position.X is > 1.1f and < 6.9f)
                .GroupBy(v => v.Position.X).ToArray();
            Check(edge.Length >= 16 && edge.All(g => g.Count() == 2 && g.First().Position == g.Last().Position &&
                g.First().Normal == g.Last().Normal && Vector2.Distance(g.First().UV, g.Last().UV) < .00001f),
                $"Different strip starts align exactly on a shared {spacing} m lattice");
        }
        // Two separated wakes on a long strip. Compare every active lattice point with
        // the unpruned analytic field, including the translated outer edges and the gap.
        var strip = new UiMeshGeometry([At(0,0),At(0,1),At(32,1),At(32,0)], [0,1,2,0,2,3]);
        var shift = new Vector2(-17.25f, 44.5f);
        var trails = new WaterDisturbance3D([
            impulse with { Center = shift + new Vector2(29, .8f), Age = .35f },
            impulse with { Center = shift + new Vector2(3, .25f), Age = .1f },
            impulse with { Center = shift + new Vector2(2.7f, .75f), Height = -.04f, Age = .26f },
            impulse with { Center = shift + new Vector2(2.5f, .45f), Age = .1f }
        ]);
        var clipped = trails.Deform(strip, shift);
        var kept = clipped.Vertices.ToArray().ToDictionary(v => new Vector2(v.Position.X, v.Position.Z));
        Check(clipped.Indices.Length < 6 * 8 * 72 && kept.Keys.All(p => p.X < 5 || p.X > 27),
            "A 32 metre strip keeps coarse ends and a flat span between distant wakes");
        int moving = 0;
        for (int x = 0; x <= 256; x++)
            for (int z = 0; z <= 8; z++)
            {
                var p = new Vector2(x, z) * .125f;
                var expected = trails.Displace(At(p.X, p.Y), shift);
                bool active = expected.Position.Y != 2 || expected.Normal != Vector3.UnitY;
                if (active) moving++;
                if (!kept.TryGetValue(p, out var actual))
                {
                    if (active) throw new Exception($"Missing displacement at {p}");
                    continue;
                }
                if (actual.Position != expected.Position || actual.Normal != expected.Normal ||
                    Vector2.Distance(actual.UV, expected.UV) > .00001f)
                    throw new Exception($"Displacement or metre UV changed at {p}");
            }
        Check(moving > 200, "Clipping preserves every moving sample and its signed slope");
        float area = 0;
        for (int i = 0; i < clipped.Indices.Length; i += 3)
        {
            var p = clipped.Vertices[(int)clipped.Indices[i]].Position;
            var q = clipped.Vertices[(int)clipped.Indices[i + 1]].Position;
            var r = clipped.Vertices[(int)clipped.Indices[i + 2]].Position;
            float twice = Vector3.Cross(q - p, r - p).Y;
            if (twice <= 0) throw new Exception("Degenerate or reversed water triangle");
            area += .5f * twice;
        }
        Check(area == 32, "Flat spans and refined patches retain the full strip area");

        var wet = combined.Displace(At(3, 1) with { UV = new(1.2f, 1) }, by, refractive: true);
        Check(Math.Abs(wet.UV.X - (1.2f + wet.Position.Y - 2)) < 1e-6f && wet.UV.Y == 1,
            "Local rise changes the refracted column depth without changing its wind weight");
        var water = Material3D.Water(tint, .65f, .123f);
        var disturbed = Material3D.DisturbedWater(tint, .65f, .123f);
        bool present = Material3D.SupportsDisturbedWater;
        Check(present == (Enum.GetName((UiMeshShader)7) == "DisturbedWater" && Material3D.SupportsWaterHeight) &&
            (present ? (int)disturbed.Shader == 7 : disturbed == water), "The loaded Core decides wake support");
        if (!present)
        {
            Check(!disturbed.TrySampleWater(uvShift, combined, center, out float h, out var n) && h == 0 && n == Vector3.UnitY,
                "Older renderers do not report a wake they cannot draw");
            return;
        }

        worst = 0;
        foreach (var v in changed.Vertices)
        {
            var local = new Vector2(v.Position.X, v.Position.Z);
            if (Vector2.Distance(local + uvShift, v.UV) > 2e-5f ||
                !water.TrySampleWater(v.UV, out float wind, out var unit) ||
                !disturbed.TrySampleWater(v.UV, combined, local + by, out float h, out var n))
                throw new Exception("The dynamic grid must preserve base wave coordinates");
            worst = Math.Max(worst, Math.Abs(h - (wind + (v.Position.Y - 2))));
            var expected = Vector3.Normalize(unit / unit.Y + v.Normal / v.Normal.Y - Vector3.UnitY);
            worst = Math.Max(worst, Vector3.Distance(expected, n));
        }
        Check(worst < 2e-5f, $"A floating object and the displaced mesh share one field under rebasing ({worst})");
        Check(water.TrySampleWater(uvShift, expired, center, out float quiet, out var up) &&
            water.TrySampleWater(uvShift, out float before, out var old) && before == quiet && old == up,
            "The original Water query is unchanged after the last disturbance");
    }

    private static void MeshFrustumTests(UiRect viewport)
    {
        var random = new Random(902);
        float Sample() => 2 * random.NextSingle() - 1;
        var min = new Vector3(-.9f, -.75f, -.55f);
        var max = new Vector3(.45f, 1.2f, .25f);
        var eye = new Vector3(2.5f, 3.2f, 2);
        var target = new Vector3(1, 0, 0);
        foreach (var projection in new[] { Matrix4x4.CreatePerspectiveFieldOfView(1, 1.7f, .1f, 56),
            Matrix4x4.CreateOrthographic(25, 17, .1f, 65) })
        {
            var camera = new Camera3D(viewport, eye, target, Vector3.UnitY, projection);
            var expected = Matrix4x4.CreateLookAt(eye, target, Vector3.UnitY) * projection;
            Check(camera.ViewProjection == expected, "Camera matrix matches the framework product");
            int inside = 0, outside = 0;
            for (int i = 0; i < 2048; i++)
            {
                var world = Matrix4x4.CreateScale(Sample(), Sample(), Sample())
                    * Matrix4x4.CreateFromYawPitchRoll(Sample(), Sample(), Sample())
                    * Matrix4x4.CreateTranslation(Sample() * 21, Sample() * 8, Sample() * 21);
                var clip = world * expected;
                // Independent reference: reject only if all eight corners
                // are outside the same plane. Include reflected transforms.
                int remaining = 63;
                for (int j = 0; j < 8 && remaining != 0; j++)
                {
                    var corner = new Vector4((j & 1) == 0 ? min.X : max.X, (j & 2) == 0 ? min.Y : max.Y,
                        (j & 4) == 0 ? min.Z : max.Z, 1);
                    var p = Vector4.Transform(corner, clip);
                    const float epsilon = 1e-5f;
                    remaining &= (p.X < -p.W - epsilon ? 1 : 0) | (p.X > p.W + epsilon ? 2 : 0)
                        | (p.Y < -p.W - epsilon ? 4 : 0) | (p.Y > p.W + epsilon ? 8 : 0)
                        | (p.Z < -epsilon ? 16 : 0) | (p.Z > p.W + epsilon ? 32 : 0);
                }
                if (camera.Visible(min, max, world) != (remaining == 0))
                    throw new InvalidOperationException($"Frustum mismatch for box {i} in projection {projection}.");
                if (remaining == 0) inside++; else outside++;
            }
            Check(inside > 0 && outside > 0, "Clip planes agree with eight transformed corners inside and outside the view");
        }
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
