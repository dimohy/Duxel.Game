using System.Numerics;
using Duxel.App;
using Duxel.Core;
using Duxel.Game;
using Duxel.Game.Content;

internal static partial class Program
{
    private static void FilmContourTests()
    {
        var surface = new UiOffscreenSurface(96, 52);
        var g = new FilmCanvas(surface);
        var stroke = new FilmPath().MoveTo(new(6, 8)).LineTo(new(27, 8)).LineTo(new(41, 8)).LineTo(new(80, 8));
        var ink = new UiColor(208, 232, 210, 92);
        g.Stroke(stroke, 4, ink);
        var row = surface.Colors.Slice(8 * 96 + 6, 74);
        Check(row.IndexOfAnyExcept(ink) < 0, "Shared stroke endpoints have no dark knots");
        g.Stroke(stroke, 4, ink);
        Check(row[21] != ink && row.IndexOfAnyExcept(row[0]) < 0, "A later stroke blends independently");
        surface.Clear(default);
        g.Ellipse(new(48, 26), new(42, 9), ink, 2);
        // The center is between four pixel centers. Include the partially covered edge pixels.
        double Width(int stride) => Enumerable.Range(0, Math.Abs(stride) == 1 ? 48 : 26)
            .Sum(i => (double)(surface.Colors[26 * 96 + 48 + stride * i].Rgba >> 24)) / (ink.Rgba >> 24);
        double[] widths = [Width(1), Width(-1), Width(96), Width(-96)];
        Check(widths.All(w => Math.Abs(w - 2) < .1) && surface.Colors[26 * 96 + 48] == default,
            $"Clock ring coverage at all four extremities: {string.Join(", ", widths.Select(w => w.ToString("F2")))}");

        var output = new UiOffscreenSurface(96, 52);
        surface.Clear(new(104, 113, 165, 127), .26f);
        output.Composite(surface, surface, 0, 0, new FilmOilPaint(strength: 0).Finish);
        Check(output.Colors.SequenceEqual(surface.Colors) && output.Depth.SequenceEqual(surface.Depth), "Oil pass bypass");
        var paint = new FilmOilPaint(grain: 2);
        output.Composite(surface, surface, 0, 0, paint.Finish);
        var first = output.View.Snapshot();
        output.Composite(surface, surface, 1, 0, paint.Finish);
        Check(!output.Colors.SequenceEqual(surface.Colors) && output.Depth.SequenceEqual(surface.Depth) &&
            output.Colors.ToArray().All(c => (c.Rgba >> 24) == 127) && output.RgbaPixels.SequenceEqual(first.RgbaPixels),
            "Canvas grain stays fixed between frames and leaves depth and opacity unchanged");
    }

    private static void FilmMotionTests()
    {
        var model = GltfModel.Load(Path.Join(AppContext.BaseDirectory, "Wayfarer.glb"));
        var clip = new GltfMotion(model, "spine");
        int root = model.FindNode("spine");
        int wrist = model.FindNode("hand.R");
        var skeleton = model.Skeleton.ToArray();
        Check(skeleton.Length == 25 && skeleton.Single(b => b.Node == root).Parent == -1 &&
            skeleton.Single(b => b.Node == wrist).Parent == model.FindNode("forearm.R") &&
            model.Cameras.Length == 2 && model.SkinCount == 1, "Blender rig hierarchy and the two gait cameras");
        Throws<InvalidDataException>(() => model.FindNode("missing"), "Missing prop anchor fails before playback");
        Throws<ArgumentOutOfRangeException>(() => clip.Sample(double.NaN, Matrix4x4.Identity), "Reject an invalid animation time");
        var path = Matrix4x4.CreateRotationY(.54f) * Matrix4x4.CreateTranslation(2, .3f, -6);
        FilmCapsule[] limb = [new(new(0, .75f, 0), new(0, .25f, -.28f), .09f)];
        var hem = new Vector3(0, .25f, -.14f);
        var covered = FilmCapsule.Drape(hem, new(0, -2), limb, 0);
        Check(Vector3.Distance(covered, new(0, .25f, -.37f)) < 1e-5f &&
            FilmCapsule.Drape(covered, new(0, -1), limb, 0) == covered,
            "The raised knee displaces the front hem without changing its height");
        Check(FilmCapsule.Drape(Vector3.UnitY, Vector2.UnitY, limb) == Vector3.UnitY,
            "Distant clothing remains unchanged");
        Throws<ArgumentOutOfRangeException>(() => FilmCapsule.Drape(hem, default, limb), "Reject a missing clothing normal");
        Throws<ArgumentOutOfRangeException>(() => new FilmCapsule(default, default, -1), "Reject a negative limb radius");
        var startPosition = Vector3.Transform(clip.Node(root).Translation, path);
        var stride = Vector3.TransformNormal(clip.Displacement, path);
        foreach (var cycles in new[] { -1.75, 0, .25, .5, .75, 1, 4.5 })
        {
            clip.Sample(cycles * clip.Period, path);
            Check(Vector3.Distance(clip.TrackPosition, startPosition + (float)cycles * stride) < 1e-5f,
                "A tracking camera follows the translated stride, preserving the visible hip sway");
        }
        clip.Sample(.15, path);
        var grip = clip.Node(wrist).Translation;
        var joints = clip.Palette(0).ToArray();
        clip.Sample(.15 - clip.Period, path);
        Check(Vector3.Distance(clip.Node(wrist).Translation + stride, grip) < 1e-5f &&
            Vector3.Distance(clip.Palette(0)[0].Translation + stride, joints[0].Translation) < 1e-5f,
            "An attachment and the skin travel together, including at negative time");
        clip.Sample(.15 + 5d * clip.Period, path);
        Check(Vector3.Distance(clip.Node(wrist).Translation - 5 * stride, grip) < 1e-5f, "Advance without resetting at each loop");
        clip.Sample(.15, path);
        Check(clip.Palette(0).SequenceEqual(joints), "A nonsequential seek recovers the same joint palette");
        var pose = model.CreatePose();
        pose.Sample(0);
        var image = new UiOffscreenSurface(270, 360);
        var camera = pose.Camera(0, new(0, 0, 270, 360));
        pose.DrawSkeleton(image, camera);
        var initial = image.View.Snapshot();
        image.Clear(default);
        clip.Sample(0, Matrix4x4.Identity);
        clip.DrawSkeleton(image, camera);
        Check(image.Colors.ToArray().Count(c => c != default) > 100 && image.RgbaPixels.SequenceEqual(initial.RgbaPixels),
            "Motion and pose overlays share the animated camera projection");

        // Wayfarer's baked take runs at 120 Hz. A fixed ankle alone would also pass a stiff,
        // sliding upper body. Check the loaded leg, free knee and torso at both half strides.
        Vector3 Point(string name) => clip.Node(model.FindNode(name)).Translation;
        float Bend(string side)
        {
            var knee = Point("shin" + side);
            var upper = Vector3.Normalize(knee - Point("thigh" + side));
            var lower = Vector3.Normalize(Point("foot" + side) - knee);
            return MathF.Acos(Math.Clamp(Vector3.Dot(upper, lower), -1, 1)) * 180 / MathF.PI;
        }
        foreach (var (side, start) in new[] { (".L", 0), (".R", 87) })
        {
            int foot = model.FindNode("foot" + side);
            clip.Sample(start / 120d, Matrix4x4.Identity);
            var anchor = clip.Node(foot).Translation;
            string free = side == ".L" ? ".R" : ".L";
            var hip = Point("spine");
            Check((side == ".L" ? -hip.X : hip.X) > .02f && Point("foot" + free).Y > anchor.Y + .1f &&
                Bend(free) is > 50 and < 80 && Bend(side) is > 8 and < 32,
                $"Weight shifts over {side} while the free knee flexes");
            clip.Sample((start + 65) / 120d, Matrix4x4.Identity);
            float pelvis = Point("thigh.R").Z - Point("thigh.L").Z;
            float shoulders = Point("upper_arm.R").Z - Point("upper_arm.L").Z;
            Check(hip.Y - Point("spine").Y is > .015f and < .06f && pelvis * shoulders < -.0002f,
                $"The hip lowers and the shoulders turn against the pelvis after {side} support");
            float drift = 0, yaw = 0, previous = 0, twist = 0;
            for (int tick = -17; tick < 157; tick++)
            {
                clip.Sample((start + tick) / 120d, Matrix4x4.Identity);
                var m = clip.Node(foot);
                if (tick <= 17) drift = Math.Max(drift, Vector3.Distance(m.Translation, anchor));
                // The local lateral axis does not collapse when the toe points at the ground.
                var lateral = Vector3.TransformNormal(Vector3.UnitX, m);
                float angle = MathF.Atan2(lateral.Z, lateral.X);
                yaw = Math.Max(yaw, Math.Abs(angle));
                if (tick > -17) twist = Math.Max(twist, Math.Abs(angle - previous));
                previous = angle;
            }
            Check(drift < .0003f && yaw < .46f && twist < .04f, $"Planted foot and smooth lift {side}, drift {drift}, yaw {yaw}, twist {twist}");
        }

        var pivots = Enumerable.Range(0, 361).Select(i => new Vector3(i / 128f, 1, 0)).ToArray();
        var lamp = new FilmPendulum(pivots, 120, .25f);
        Check(lamp.Offset(2) == -Vector3.UnitY * .25f, "A constant velocity produces no artificial swing");
        for (int i = 0; i < pivots.Length; i++) pivots[i].X += .082f * MathF.Cos(i * .04f);
        lamp = new FilmPendulum(pivots, 120, .25f);
        var p = lamp.Offset(.32);
        Check(Math.Abs(p.X) > .002f && Math.Abs(p.Length() - .25f) < 1e-6f && lamp.Offset(3).Y < 0 &&
            p == lamp.Offset(.32), "Lantern lags the wrist at constant length and is seekable");
        Throws<ArgumentOutOfRangeException>(() => lamp.Offset(-.01), "No implicit pendulum extrapolation");
        Throws<ArgumentException>(() => new FilmPendulum([default, new(float.NaN)], 120, .25f), "Invalid pivot sample rejected");

        var scarf = new FilmStrand(pivots, 120, .84f, 12, acceleration: (t, v) => new(-8, v, 2));
        var points = new Vector3[13];
        scarf.Sample(1.917, points);
        Check(points[0] == Vector3.Zero && points[^1].X < -.1f && points[^1].Y < 0 &&
            Enumerable.Range(1, 12).All(i => Math.Abs(Vector3.Distance(points[i - 1], points[i]) - .07f) < 1e-6f),
            "Wind bends the scarf without stretching it between samples");
        var end = points[^1];
        scarf.Sample(scarf.Duration, points);
        scarf.Sample(0, points);
        Check(points[^1] == -Vector3.UnitY * .84f, "Strand starts vertical");
        scarf.Sample(1.917, points);
        Check(points[^1] == end, "Seeking restores the same cloth position");
        Throws<ArgumentException>(() => scarf.Sample(0, new Vector3[12]), "Require space for the knot and all free points");
        Throws<ArgumentOutOfRangeException>(() => new FilmStrand(pivots, 120, 1, 0), "Require at least one segment");
        Throws<ArgumentException>(() => new FilmStrand(pivots, 120, 1, 2, acceleration: (_, _) => new(float.NaN)),
            "Invalid wind samples fail during preparation");
    }

    private static void FilmAssetTests(string output, IPlatformTextBackend text)
    {
        var project = new FilmProject(AppContext.BaseDirectory, text);
        FilmLightingTests(project);
        var model = project.ReadModel("Wayfarer.glb");
        var part = model.Parts.ToArray().First(p => p.MaterialName == "Bodice");
        Check(Math.Abs(part.Material.Color.Y * 255 - 103) < 1, "Film model uses display colors");
        var b = new FilmMeshBuilder { Material = FilmMaterial.Fabric };
        b.Append(part.Geometry, 0x854013);
        var cloth = b.Build();
        var v = cloth.Vertices[0];
        var src = part.Geometry.Vertices[0];
        Check(v.Normal == src.Normal && v.Weights == src.Weights && v.Joints == src.Joints &&
            v.Color == new UiColor(0x85, 0x40, 0x13) && cloth.RequiredJoints == part.Geometry.RequiredJoints,
            "Appending tinted clothing preserves joint indices, weights and normals");
        var assets = new FilmProject(output, text);
        Throws<InvalidDataException>(() => assets.Asset("../outside"), "Require relative project assets");
        var folder = Directory.CreateDirectory(Path.Join(output, "images")).FullName;
        var a = new UiOffscreenSurface(8, 8);
        a.Clear(new(255, 0, 0, 128));
        DuxelFrameCapture.SavePng(Path.Join(folder, "000011.png"), a.View.Snapshot());
        var scene = new FilmScene("Clip", 0, 2) { Sequence = "images", FirstImage = 11, Background = "#0000ff" };
        var document = new FilmDocument(8, 8, 12, 2, [scene]);
        Throws<FileNotFoundException>(() => assets.Create(document), "Inspect every image path before the first frame");
        var second = Path.Join(folder, "000012.png");
        a.Clear(new(50, 40, 35));
        DuxelFrameCapture.SavePng(second, a.View.Snapshot());
        DuxelFrameCapture.SavePng(Path.Join(folder, "000013.png"), new UiOffscreenSurface(7, 8).View.Snapshot());
        Throws<InvalidDataException>(() => assets.Create(document with { Scenes = [scene with { FirstImage = 12 }] }),
            "Reject mismatched Blender image dimensions during preparation");
        var film = assets.Create(document);
        Check(film.Preview(1).RgbaPixels[0] == 50 &&
            film.Preview(0).RgbaPixels.AsSpan(0, 4).SequenceEqual(new byte[] { 128, 0, 127, 255 }),
            "Numbered PNGs use the selected offset and composite straight alpha");
        Throws<InvalidDataException>(() => assets.Create(document with { Scenes = [scene with { ShowSkeleton = true }] }),
            "Skeleton display requires a mesh with a skin");
        Throws<ArgumentException>(() => FilmExport.Run(film, new(FilmAction.Preview, 0, 2), output),
            "A preview always selects just one frame");
    }
}
