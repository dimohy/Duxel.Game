using System.Numerics;
using System.Reflection;
using System.Runtime.InteropServices;
using Duxel.App;
using Duxel.Core;
using Duxel.Game;
using Duxel.Game.Content;
using Duxel.Platform.Linux;
using Duxel.Platform.Windows;

internal static partial class Program
{
    private record struct RayAnswer(bool Found, int Part, int First, float Distance, Vector2 Coordinates, Vector3 Normal, bool Blocked);

    /// <summary>Rays and film lighting on the graphics adapter. The CPU decides what is right.</summary>
    private static void MeshRayGpuTests()
    {
        if (!Gpu.IsAvailable)
        {
            Console.WriteLine($"SKIP rays on the graphics adapter. {(Gpu.Mode == GpuMode.Cpu ? "Loops stay on the CPU." : Gpu.Adapter)}");
            return;
        }
        Console.WriteLine(Gpu.Adapter);
        var mode = Gpu.Mode;
        var folder = Directory.CreateTempSubdirectory("duxel-rays-");
        try
        {
            RayLoopTests();
            RayCopies();
            using var linux = OperatingSystem.IsLinux() ? new LinuxPlatformTextBackend() : null;
            IPlatformTextBackend text = linux == null ? WindowsPlatformTextBackend.Instance : linux;
            FilmLightGpuTests(folder.FullName, text);
        }
        finally
        {
            Gpu.Mode = mode;
            folder.Delete(true);
        }
    }

    private static void RayLoopTests()
    {
        var random = new Random(7);
        Vector3 Inside(float size) => (new Vector3(random.NextSingle(), random.NextSingle(), random.NextSingle()) - new Vector3(.5f)) * size;
        UiMeshGeometry Shards(int count)
        {
            var vertices = new UiMeshVertex[count * 3];
            for (int i = 0; i < count; i++)
            {
                var center = Inside(12);
                for (int k = 0; k < 3; k++) vertices[i * 3 + k] = new(center + Inside(2), Vector3.UnitY, default, default);
            }
            return new(vertices, [.. Enumerable.Range(0, vertices.Length).Select(i => (uint)i)]);
        }
        UiMeshGeometry[] parts = [Shards(300), Shards(500), Shards(40)];
        var rays = new Ray3D[4096];
        for (int i = 0; i < rays.Length; i++)
        {
            var origin = Inside(20);
            rays[i] = new(origin, i % 5 == 0 ? -Vector3.UnitY : Vector3.Normalize(Inside(8) - origin));
        }
        var scene = new MeshRayScene();
        void Pose(int count, float angle)
        {
            scene.Begin();
            for (int i = 0; i < count; i++) scene.Add(i, parts[i], Matrix4x4.CreateRotationY(angle * (i + 1)));
            scene.End();
        }
        Pose(3, 0);
        SameRays(scene, rays, "Rays in a loop find the triangles of the CPU");
        Pose(3, .7f);
        SameRays(scene, rays, "Rays follow a moved scene");
        SameRays(scene, rays, "Rays pass through rejected hits", hit => hit.Part != 1 && (int)(hit.Coordinates.X * 6) % 2 == 0);
        Pose(1, .2f);
        SameRays(scene, rays, "A smaller scene has no old triangles");
        scene.Begin();
        scene.End();
        SameRays(scene, rays, "An empty scene stops no ray");
        Pose(2, 1);

        Gpu.Mode = GpuMode.Adapter;
        using var blocked = new GpuArray<int>(64);
        float far = 9;
        Action<int> look = i => blocked[i] = scene.Occluded(rays[i], 0, i == 33 ? far : 9) ? 1 : -1;
        far = 0;
        Throws<InvalidOperationException>(() =>
        {
            Gpu.For(64, look);
            Gpu.Finish();
        }, "An invalid ray is reported after the loop");
        far = 9;
        Gpu.For(64, look);
        Check(blocked.Values.IndexOf(0) < 0, "Loops go on after an invalid ray");
        scene.Begin();
        Throws<InvalidOperationException>(() =>
        {
            Gpu.For(64, look);
            Gpu.Finish();
        }, "An unfinished scene cannot be used in a loop");
        scene.End();
    }

    /// <summary>Copies around loops with rays, as film lighting makes them.</summary>
    private static void RayCopies()
    {
        const int size = 16384, parts = 4;
        var random = new Random(5);
        Vector3 Inside(float width) => (new Vector3(random.NextSingle(), random.NextSingle(), random.NextSingle()) - new Vector3(.5f)) * width;
        var vertices = new UiMeshVertex[9000];
        for (int i = 0; i < vertices.Length; i += 3)
        {
            var center = Inside(12);
            for (int k = 0; k < 3; k++) vertices[i + k] = new(center + Inside(2), Vector3.UnitY, default, default);
        }
        var scene = new MeshRayScene();
        scene.Begin();
        scene.Add(0, new UiMeshGeometry(vertices, [.. Enumerable.Range(0, vertices.Length).Select(i => (uint)i)]), Matrix4x4.Identity);
        scene.End();
        Gpu.Mode = GpuMode.Adapter;
        using var stamps = new GpuArray<int>(size);
        using var light = new GpuArray<Vector3>(parts * size);
        using var copy = new GpuArray<Vector3>(parts * size);
        var values = new Vector3[parts * size];
        var ready = new int[size];
        var blank = new Vector3[parts * size];
        Array.Fill(blank, -Vector3.One);
        int first = 0;
        Action<int> trace = i =>
        {
            int hits = 0;
            var origin = new Vector3(i % 128 - 64, i / 128 - 64, 80) * .1f;
            for (int k = 0; k < 16; k++) if (scene.Occluded(new Ray3D(origin, Vector3.Normalize(new Vector3(.1f, .05f + k * .001f, -1))), .001f, 30)) hits++;
            light[first + i] = new Vector3(first + i, stamps[i], hits);
        };
        string[] ways = ["copied to the CPU", "copied to another array", "replaced from the CPU"];
        var wrong = new int[ways.Length];
        for (int round = 0; round < 90; round++)
        {
            int way = round % ways.Length;
            // The input of a loop is replaced while the one before it may still read it.
            for (int part = 0; part < parts; part++)
            {
                Array.Fill(ready, round * parts + part);
                stamps.CopyFrom(ready);
                first = part * size;
                Gpu.For(size, trace);
            }
            if (way == 1) light.CopyTo(copy);
            if (way == 2) light.CopyFrom(blank);
            (way == 1 ? copy : light).CopyTo(values);
            bool right = true;
            if (way == 2) right = values.AsSpan().SequenceEqual(blank);
            else for (int i = 0; i < values.Length; i++) right &= values[i].X == i && values[i].Y == round * parts + i / size;
            if (!right) wrong[way]++;
        }
        for (int way = 0; way < ways.Length; way++) Check(wrong[way] == 0, $"Light from rays is complete when it is {ways[way]} ({wrong[way]} of {90 / ways.Length} rounds are wrong)");

        // The first run of a long loop waits after its first part.
        const int width = 1280, height = 720;
        using var picture = new GpuArray<Vector4>(width * height);
        var pixels = new Vector4[width * height];
        Gpu.For(width, height, (x, y) => picture[y * width + x] = new Vector4(-1));
        picture.CopyTo(pixels);
        Gpu.For(width, height, (x, y) =>
        {
            int hits = 0;
            var origin = new Vector3(x - width / 2, y - height / 2, 800) * .01f;
            for (int k = 0; k < 16; k++) if (scene.Occluded(new Ray3D(origin, Vector3.Normalize(new Vector3(.1f, .05f + k * .001f, -1))), .001f, 30)) hits++;
            picture[y * width + x] = new Vector4(1, hits, x, y);
        });
        picture.CopyTo(pixels);
        int old = pixels.Count(pixel => pixel.X != 1);
        Check(old == 0, $"The first run of a long loop with rays is complete ({old} of {pixels.Length} pixels are old)");
    }

    private static void SameRays(MeshRayScene scene, Ray3D[] rays, string name, Func<MeshRayHit, bool>? accept = null)
    {
        using var answers = new GpuArray<RayAnswer>(rays.Length);
        Action<int> search = i =>
        {
            bool found = scene.Intersect(rays[i], .001f, 30, out var hit, accept);
            answers[i] = new(found, hit.Part, hit.FirstIndex, hit.Distance, hit.Coordinates, hit.Normal, scene.Occluded(rays[i], .001f, 30, accept));
        };
        Gpu.Mode = GpuMode.Adapter;
        Gpu.For(rays.Length, search);
        var actual = answers.Values.ToArray();
        Gpu.Mode = GpuMode.Cpu;
        Gpu.For(rays.Length, search);
        var expected = answers.Values;
        int others = 0;
        for (int i = 0; i < actual.Length; i++)
        {
            var (a, b) = (actual[i], expected[i]);
            bool same = a.Found == b.Found && a.Blocked == b.Blocked && a.Part == b.Part && a.First == b.First &&
                MathF.Abs(a.Distance - b.Distance) < 1e-3f && Vector2.Distance(a.Coordinates, b.Coordinates) < 1e-3f && Vector3.Distance(a.Normal, b.Normal) < 1e-3f;
            if (!same) others++;
        }
        // An adapter may decide otherwise where a ray meets an edge.
        Check(others <= 4, $"{name} ({others} of {actual.Length} rays differ)");
    }

    private static void FilmLightGpuTests(string folder, IPlatformTextBackend text)
    {
        var lamp = new FilmLight("AREA", [-1, 3, 1], [.35f, -.42f, -.74f], [1, .75f, .55f], 24, 1.4f);
        var rig = new FilmLightRig([lamp], AreaSamples: 3)
        {
            TraceShadows = true, IndirectSamples = 2, Environment = [.05f, .1f, .22f], PixelFilter = "gaussian"
        };
        var figure = new FilmScene("Actor", 0, 8) { Model = "Wayfarer.glb", Camera = 0, Supersample = 2, Lighting = rig, Shadows = 1 };
        SameFilm(new(AppContext.BaseDirectory, text), new(72, 128, 30, 8, [figure]), "a moving figure");

        WriteRoom(folder);
        var room = new FilmScene("Room", 0, 8)
        {
            Model = "room.gltf", View = new([.4f, 1.7f, 3.4f], [0, .7f, 0]), Supersample = 2, Shadows = .8f,
            Lighting = rig with
            {
                Lamps = [lamp, new("POINT", [.8f, 1.6f, 1.2f], [0, 0, 0], [1, .5f, .4f], 40, .3f), new("SUN", [0, 5, 0], [.3f, -.8f, -.4f], [1, .95f, .9f], 1.2f, 0)],
                PixelFilter = null
            }
        };
        SameFilm(new(folder, text), new(128, 96, 30, 8, [room]), "pictures, cutouts and all kinds of materials");
        var studio = room with { Lighting = room.Lighting! with
        {
            IndirectBounces = 3, GlossyReflections = true, StandardSrgb = true, PixelFilter = "gaussian"
        }};
        SameFilm(new(folder, text), new(128, 96, 30, 8, [studio]), "multi-bounce lighting and glossy reflections");

        var surface = studio with { Lighting = studio.Lighting! with
        {
            Subsurface = [new("Floor", [.11f, .055f, .025f], .65f, 6)]
        }};
        SameFilm(new(folder, text), new(128, 96, 30, 8, [surface]), "surface diffusion and directional highlights");

        WriteSurface(folder, "combed", false, .8f, true);
        var brushed = studio with { Model = "combed.gltf", View = new([0, 0, 3], [0, 0, 0], 32) };
        SameFilm(new(folder, text), new(96, 96, 30, 8, [brushed]), "authored vertex tangents and rotated anisotropy");

        // Another loop of the program finds out that the adapter was reset. The film goes on without an error in any scene.
        var film = new FilmProject(folder, text).Create(new(96, 96, 30, 8, [room with { End = 4 }, room with { Name = "Night", Start = 4, Shadows = .3f }]));
        var (day, night) = (film.Preview(0).RgbaPixels.ToArray(), film.Preview(5).RgbaPixels.ToArray());
        using var mine = new GpuArray<int>(8);
        Fail("finish the work", -4);
        Throws<InvalidOperationException>(() =>
        {
            Gpu.For(8, i => mine[i] = i);
            _ = mine.Values.Length;
        }, "A loop reports that the adapter was reset");
        Fail(null, 0);
        mine.Clear();
        Gpu.For(8, i => mine[i] = i);
        Check(mine[7] == 7 && film.Preview(5).RgbaPixels.SequenceEqual(night) && film.Preview(0).RgbaPixels.SequenceEqual(day), "All scenes of a film go on after a reset");
        ForgetResets();
        Film Open() => new FilmProject(folder, text).Create(new(480, 270, 30, 8, [room]));
        ResetWithinFrame(Open, false, false);
        ResetWithinFrame(Open, true, false);
        ResetWithinFrame(Open, true, true);
    }

    /// <summary>The adapter is reset after the first part of a frame was lit. The frame fails, because that light is lost.</summary>
    /// <param name="byOther">Another part of the program notices the reset first and goes on.</param>
    /// <param name="isShort">The pictures of the film find no memory on the adapter at first, so the CPU keeps them too.</param>
    private static void ResetWithinFrame(Func<Film> open, bool byOther, bool isShort)
    {
        var expected = open().Preview(0).RgbaPixels.ToArray();
        var film = open();
        if (!isShort) film.Preview(0);
        // Until the time of a new program is known, every loop goes to the adapter at once. Otherwise a fast one may get the whole frame together.
        typeof(Gpu).GetMethod("ClearCache", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [null]);
        int parts = 0;
        Answer((right, step) =>
        {
            if (isShort && step.StartsWith("reserve", StringComparison.Ordinal) && Environment.StackTrace.Contains("Texels", StringComparison.Ordinal)) return -2;
            if (step != "start the work" || !Environment.StackTrace.Contains("Flush", StringComparison.Ordinal) || ++parts != 2) return right;
            if (!byOther) return -4;
            var device = Hidden(typeof(Gpu), "_device").GetValue(null)!;
            Apart(() => device.GetType().GetMethod("Lose", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(device, null));
            return right;
        });
        Throws<FilmFrameException>(() => film.Preview(0), (byOther ? "Another loop has noticed that light of a frame is lost" : "A frame that has lost light fails") + (isShort ? " after a shortage" : ""));
        Fail(null, 0);
        Check(film.Preview(0).RgbaPixels.SequenceEqual(expected), "The next frame is right");
        ForgetResets();
    }

    private static void SameFilm(FilmProject project, FilmDocument document, string name)
    {
        Gpu.Mode = GpuMode.Cpu;
        var expected = project.Create(document).Preview(0).RgbaPixels;
        Gpu.Mode = GpuMode.Adapter;
        int before = Gpu.Report.Sum(loop => loop.Runs);
        var film = project.Create(document);
        var actual = film.Preview(0).RgbaPixels;
        Check(Gpu.Report.Sum(loop => loop.Runs) > before, $"The adapter lights {name}");
        var shot = ((Array)Hidden(typeof(Film), "_scenes").GetValue(film)!).GetValue(0)!;
        var model = ((FilmDraw)shot.GetType().GetProperty("Draw")!.GetValue(shot)!).Target!;
        var lighting = Hidden(model.GetType(), "_lamps").GetValue(model)!;
        var tree = (MeshRayScene)Hidden(lighting.GetType(), "_rays").GetValue(lighting)!;
        bool Pending() => (bool)Hidden(typeof(MeshRayScene), "_treePending").GetValue(tree)!;
        Check(Pending() == Gpu.SupportsRayQueries, $"Only hardware lighting defers the CPU tree: {name}");
        int others = 0, largest = 0;
        for (int i = 0; i < expected.Length; i++)
        {
            int off = Math.Abs(expected[i] - actual[i]);
            if (off > 1) others++;
            largest = Math.Max(largest, off);
        }
        Check(others <= expected.Length / 2000, $"The picture is the one of the CPU: {name} ({others} of {expected.Length} values differ by more than 1, at most by {largest})");
        film.Preview(7);
        Gpu.Mode = GpuMode.Cpu;
        Check(!Gpu.SupportsRayQueries && film.Preview(0).RgbaPixels.SequenceEqual(expected) && !Pending(),
            $"Switching to the CPU rebuilds the current pose: {name}");
        Gpu.Mode = GpuMode.Adapter;
        Check(film.Preview(0).RgbaPixels.SequenceEqual(actual), $"The same frame has the same pixels again: {name}");

        // The driver may reset the adapter in the middle of a film.
        Fail("finish the work", -4);
        Throws<FilmFrameException>(() => film.Preview(0), $"Report that the adapter was reset: {name}");
        Fail(null, 0);
        Check(film.Preview(0).RgbaPixels.SequenceEqual(actual), $"The film goes on after a reset: {name}");
        ForgetResets();
    }

    /// <summary>A floor with color, relief and roughness maps, leaves with holes, velvet, a glowing lamp and an unlit sign.</summary>
    private static void WriteRoom(string folder)
    {
        var leaf = new UiOffscreenSurface(16, 16);
        for (int i = 0; i < 256; i++)
        {
            int x = i % 16 - 8, y = i / 16 - 8;
            leaf.Colors[i] = new((byte)(90 + i * 37 % 120), (byte)(100 + i * 11 % 150), (byte)(i * 53 % 200), (byte)(x * x + y * y < 45 ? 255 : 40));
        }
        DuxelFrameCapture.SavePng(Path.Join(folder, "leaf.png"), leaf.View.Snapshot());
        // Positions, normals, texture coordinates and colors of one square.
        float[] numbers =
        [
            -1, -1, 0, 1, -1, 0, 1, 1, 0, -1, 1, 0,
            0, 0, 1, 0, 0, 1, 0, 0, 1, 0, 0, 1,
            0, 1, 1, 1, 1, 0, 0, 0,
            1, 1, 1, 1, .5f, .9f, 1, 1, 1, .6f, .5f, 1, .8f, 1, .7f, 1
        ];
        uint[] corners = [0, 1, 2, 0, 2, 3];
        File.WriteAllBytes(Path.Join(folder, "square.bin"), [.. MemoryMarshal.AsBytes(numbers.AsSpan()), .. MemoryMarshal.AsBytes(corners.AsSpan())]);
        var squares = Enumerable.Range(0, 5).Select(i => $$"""{"primitives":[{"attributes":{"POSITION":0,"NORMAL":1,"TEXCOORD_0":2,"COLOR_0":3},"indices":4,"material":{{i}} }]}""");
        File.WriteAllText(Path.Join(folder, "room.gltf"), """
            {
              "asset": {"version":"2.0"}, "scene": 0, "scenes": [{"nodes":[0,1,2,3,4,5,6]}],
              "extensionsUsed": ["KHR_materials_anisotropy","KHR_materials_sheen","KHR_materials_specular","KHR_materials_emissive_strength","KHR_materials_unlit"],
              "nodes": [
                {"mesh":0,"rotation":[-0.70710678,0,0,0.70710678],"scale":[3,3,3]},
                {"mesh":1,"translation":[-0.7,0.9,-0.3],"scale":[0.6,0.6,0.6]},
                {"mesh":1,"translation":[-0.2,1,0.2],"rotation":[0,0.38268343,0,0.92387953],"scale":[0.5,0.5,0.5]},
                {"mesh":1,"translation":[0.1,0.6,0.6],"rotation":[-0.5,0,0,0.8660254],"scale":[0.4,0.4,0.4]},
                {"mesh":2,"translation":[0.9,0.7,-0.6],"rotation":[0,-0.25881905,0,0.96592583],"scale":[0.7,0.7,0.7]},
                {"mesh":3,"translation":[0.6,0.5,0.9],"scale":[0.15,0.15,0.15]},
                {"mesh":4,"translation":[0,1.7,-1],"scale":[0.8,0.2,1]}
              ],
              "meshes": [SQUARES],
              "materials": [
                {"name":"Floor","normalTexture":{"index":0,"scale":0.3},"pbrMetallicRoughness":{"baseColorTexture":{"index":0},"metallicRoughnessTexture":{"index":0},"metallicFactor":0.7,"roughnessFactor":0.9}},
                {"alphaMode":"MASK","alphaCutoff":0.5,"doubleSided":true,"pbrMetallicRoughness":{"baseColorTexture":{"index":0},"metallicFactor":0}},
                {"doubleSided":true,"pbrMetallicRoughness":{"baseColorFactor":[0.5,0.1,0.2,1],"metallicFactor":0,"roughnessFactor":0.7},
                 "extensions":{"KHR_materials_anisotropy":{"anisotropyStrength":0.77,"anisotropyRotation":0.42,"anisotropyTexture":{"index":0}},"KHR_materials_sheen":{"sheenColorFactor":[0.9,0.6,0.7],"sheenRoughnessFactor":0.4},"KHR_materials_specular":{"specularFactor":0.8,"specularColorFactor":[1,0.8,0.6]}}},
                {"doubleSided":true,"pbrMetallicRoughness":{"baseColorFactor":[0,0,0,1],"metallicFactor":0},"emissiveFactor":[1,0.6,0.3],"extensions":{"KHR_materials_emissive_strength":{"emissiveStrength":5}}},
                {"pbrMetallicRoughness":{"baseColorTexture":{"index":0}},"extensions":{"KHR_materials_unlit":{}}}
              ],
              "textures": [{"source":0}], "images": [{"uri":"leaf.png"}], "buffers": [{"byteLength":216,"uri":"square.bin"}],
              "bufferViews": [{"buffer":0,"byteLength":192},{"buffer":0,"byteOffset":192,"byteLength":24}],
              "accessors": [
                {"bufferView":0,"componentType":5126,"count":4,"type":"VEC3","min":[-1,-1,0],"max":[1,1,0]},
                {"bufferView":0,"byteOffset":48,"componentType":5126,"count":4,"type":"VEC3"},
                {"bufferView":0,"byteOffset":96,"componentType":5126,"count":4,"type":"VEC2"},
                {"bufferView":0,"byteOffset":128,"componentType":5126,"count":4,"type":"VEC4"},
                {"bufferView":1,"componentType":5125,"count":6,"type":"SCALAR"}
              ]
            }
            """.Replace("SQUARES", string.Join(',', squares)));
    }
}
