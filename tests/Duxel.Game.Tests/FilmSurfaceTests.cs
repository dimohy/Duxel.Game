using System.Numerics;
using System.Runtime.InteropServices;
using Duxel.Core;
using Duxel.Game;
using Duxel.Game.Content;
using Duxel.Platform.Linux;
using Duxel.Platform.Windows;

internal static partial class Program
{
    private static void FilmTransportTests()
    {
        var folder = Directory.CreateTempSubdirectory("film-material-");
        try
        {
            using var linux = OperatingSystem.IsLinux() ? new LinuxPlatformTextBackend() : null;
            IPlatformTextBackend text = linux == null ? WindowsPlatformTextBackend.Instance : linux;
            var project = new FilmProject(folder.FullName, text);
            WriteSurface(folder.FullName, "plain", false, 0);
            WriteSurface(folder.FullName, "fiber", false, .85f);
            WriteSurface(folder.FullName, "rotated", false, .85f, true);
            WriteSurface(folder.FullName, "camera", false, .85f, cameraOnly: true);
            WriteSurface(folder.FullName, "cameraRotated", false, .85f, true, cameraOnly: true);
            WriteSurface(folder.FullName, "mixed", false, .85f, cameraOnly: true, secondTile: true);
            WriteSurface(folder.FullName, "mixedRotated", false, .85f, true, cameraOnly: true, secondTile: true);
            WriteSurface(folder.FullName, "weave", false, .85f, varying: true);
            WriteSurface(folder.FullName, "cameraWeave", false, .85f, cameraOnly: true, varying: true);
            WriteSurface(folder.FullName, "mirror", false, .85f, mirror: true);
            WriteSurface(folder.FullName, "mirrorAuthored", false, .85f, rotate: true, cameraOnly: true, mirror: true);
            WriteSurface(folder.FullName, "shadow", true, 0);
            WriteSurface(folder.FullName, "backdrop", true, 0, cameraOnly: true);
            WriteSurface(folder.FullName, "principled", false, .85f, cycles: true);
            float aspect = MathF.Sqrt(1 - .9f * .85f);
            float narrow = .26f * .26f * aspect;
            float wide = .26f * .26f / aspect;
            WriteSurface(folder.FullName, "equivalent", false, MathF.Sqrt((wide - narrow) / (1 - narrow)),
                roughness: MathF.Sqrt(narrow));
            var lamp = new FilmLight("SUN", [0, 0, 3], [-1, 0, -1], [1, 1, 1], 2, 0);
            var rig = new FilmLightRig([lamp], Bounce: 0) { TraceShadows = true, StandardSrgb = true };
            UiImageData Render(string name, FilmLightRig settings)
            {
                var scene = new FilmScene("Material", 0, 1)
                {
                    Model = name + ".gltf", View = new([0, 0, 3], [0, 0, 0], 32),
                    Shadows = 1, Lighting = settings
                };
                return project.Create(new(96, 96, 30, 1, [scene])).Preview(0);
            }
            static int Channel(UiImageData image, int x, int y, int channel) => image.RgbaPixels[(y * 96 + x) * 4 + channel];
            var plain = Render("plain", rig);
            var along = Render("fiber", rig);
            var across = Render("rotated", rig);
            int before = Gpu.Report.Sum(loop => loop.Runs);
            foreach (string name in new[] { "camera", "mixed" })
            {
                var a = Render(name, rig);
                var b = Render(name + "Rotated", rig);
                int changed = 0;
                for (int i = 0; i < a.RgbaPixels.Length; i += 4)
                    if (a.RgbaPixels[i] != b.RgbaPixels[i]) changed++;
                int left = Channel(a, 48, 48, 0), right = Channel(b, 48, 48, 0);
                Console.WriteLine($"{name} {Gpu.Mode} center={left}/{right} changed={changed}/9216 GPU runs={Gpu.Report.Sum(loop => loop.Runs) - before}");
                Check(left > right + 5 && changed == 96 * 96, "Camera-only surfaces preserve the direction of the highlight");
                Check(a.RgbaPixels.AsSpan().SequenceEqual(along.RgbaPixels) && b.RgbaPixels.AsSpan().SequenceEqual(across.RgbaPixels),
                    "A camera-only tile matches the ordinary tile in both directions");
            }
            if (Gpu.Mode == GpuMode.Adapter)
                Check(Gpu.Report.Sum(loop => loop.Runs) > before, "The graphics adapter shaded the camera-only tiles");
            var weave = Render("weave", rig);
            var cameraWeave = Render("cameraWeave", rig);
            Check(weave.RgbaPixels.AsSpan().SequenceEqual(cameraWeave.RgbaPixels),
                "Varying vertex tangents agree between regular and camera-only tiles");
            // The narrow lobe fades from the left edge to the middle of this crop.
            int edge = Channel(weave, 0, 48, 0), inner = Channel(weave, 9, 48, 0), middle = Channel(weave, 48, 48, 0);
            Check(edge > inner + 5 && inner > middle + 3,
                "Varying vertex tangents interpolate across a clipped camera-only tile");
            var diagonal = rig with { Lamps = [lamp with { Forward = [1, -1, -1] }] };
            var mirrored = Render("mirror", diagonal);
            int grain = Channel(mirrored, 48, 48, 0), isotropic = Channel(Render("plain", diagonal), 48, 48, 0);
            Check(mirrored.RgbaPixels.AsSpan().SequenceEqual(Render("mirrorAuthored", diagonal).RgbaPixels) &&
                grain > isotropic + 5,
                $"Mirroring preserves the handedness of both UV-derived and authored grain ({grain} vs {isotropic})");
            var principled = Render("principled", rig);
            var equivalent = Render("equivalent", rig);
            Check(principled.RgbaPixels.Zip(equivalent.RgbaPixels).All(p => Math.Abs(p.First - p.Second) <= 1) &&
                Math.Abs(Channel(principled, 48, 48, 0) - Channel(along, 48, 48, 0)) > 1,
                "Cycles widths match their standard glTF equivalent without changing native glTF");
            Check(Channel(along, 48, 48, 0) > Channel(across, 48, 48, 0) + 5,
                "A quarter turn of the tangent changes the highlight across the fibre");
            var vertical = rig with { Lamps = [lamp with { Forward = [0, -1, -1] }] };
            Check(Channel(Render("rotated", vertical), 48, 48, 0) > Channel(Render("fiber", vertical), 48, 48, 0) + 5,
                "Rotating the light switches the bright tangent");
            var scatter = rig with { Subsurface = [new("Tile", [.08f, .02f, .004f], .85f, 16)] };
            var constant = Render("plain", scatter);
            Check(Math.Abs(Channel(plain, 48, 48, 0) - Channel(constant, 48, 48, 0)) <= 1,
                "Uniform diffuse illumination is preserved after diffusion");
            var hard = Render("shadow", rig);
            var backdrop = Render("backdrop", rig);
            var mapped = rig with { TraceShadows = false };
            Check(Channel(Render("camera", mapped), 48, 48, 0) > Channel(Render("cameraRotated", mapped), 48, 48, 0) + 5,
                "The surface tangent is independent of traced shadows");
            Check(Channel(plain, 39, 48, 0) > Channel(hard, 39, 48, 0) + 20 &&
                Channel(plain, 39, 48, 0) == Channel(backdrop, 39, 48, 0),
                "A camera-only instance stays out of the ray tree even when the same mesh also casts shadows");
            Check(Channel(Render("plain", mapped), 39, 48, 0) == Channel(Render("backdrop", mapped), 39, 48, 0),
                "Camera-only nodes leave the shadow map and its bounds unchanged");
            var sky = rig with { IndirectSamples = 16, Environment = [1, 1, 1], GlossyReflections = true };
            Check(Render("plain", sky).RgbaPixels.AsSpan().SequenceEqual(Render("backdrop", sky).RgbaPixels),
                "Camera-only geometry outside the field of view cannot tint the subject");
            var soft = Render("shadow", scatter);
            int red = 0, blue = 0;
            for (int y = 38; y < 58; y++)
            for (int x = 36; x < 43; x++)
            {
                red += Channel(soft, x, y, 0) - Channel(hard, x, y, 0);
                blue += Channel(soft, x, y, 2) - Channel(hard, x, y, 2);
            }
            Check(red > 1400 && red > 2 * blue, $"Longer red transport reaches farther into the shadow ({red}, {blue})");
        }
        finally { folder.Delete(true); }
    }

    private static void WriteSurface(string folder, string name, bool shadow, float strength, bool rotate = false,
        bool cameraOnly = false, bool cycles = false, float roughness = .26f, bool secondTile = false,
        bool varying = false, bool mirror = false)
    {
        Vector3[] positions = [new(-1, -1, 0), new(1, -1, 0), new(1, 1, 0), new(-1, 1, 0)];
        Vector2[] uv = [new(0, 0), new(1, 0), new(1, 1), new(0, 1)];
        Vector4[] tangents = [new(1, 0, 0, 1), new(1, 0, 0, 1), new(1, 0, 0, 1), new(1, 0, 0, 1)];
        if (varying) tangents[1] = tangents[2] = new(0, 1, 0, 1);
        ushort[] indices = [0, 1, 2, 0, 2, 3];
        File.WriteAllBytes(Path.Join(folder, name + ".bin"), [.. MemoryMarshal.AsBytes(positions.AsSpan()),
            .. MemoryMarshal.AsBytes(uv.AsSpan()), .. MemoryMarshal.AsBytes(tangents.AsSpan()), .. MemoryMarshal.AsBytes(indices.AsSpan())]);
        var blocker = shadow ? """,{"mesh":0,"translation":[1,0,1],"scale":[0.35,0.85,1]}""" : "";
        const string camera = "\"extras\":{\"duxelCameraOnly\":true},";
        if (cameraOnly && shadow) blocker = blocker.Insert(2, camera);
        if (secondTile) blocker = """,{"mesh":0,"translation":[10,0,0]}""";
        var tangent = rotate || varying ? ""","TANGENT":2""" : "";
        var rotation = mirror ? MathF.PI / 4 : rotate ? MathF.PI / 2 : 0;
        var scale = mirror ? "\"scale\":[-1,1,1]," : "";
        var extras = cycles ? "\"extras\":{\"duxelCyclesAnisotropy\":true}," : "";
        File.WriteAllText(Path.Join(folder, name + ".gltf"), FormattableString.Invariant($$"""
            {
              "asset":{"version":"2.0"}, "scene":0, "scenes":[{"nodes":[{{(blocker.Length != 0 ? "0,1" : "0")}}]}],
              "nodes":[{ {{(cameraOnly && !shadow ? camera : "")}}{{scale}}"mesh":0}{{blocker}}],
              "extensionsUsed":["KHR_materials_anisotropy"],
              "meshes":[{"primitives":[{"attributes":{"POSITION":0,"TEXCOORD_0":1{{tangent}} },"indices":3,"material":0}]}],
              "materials":[{"name":"Tile",{{extras}}"pbrMetallicRoughness":{"baseColorFactor":[0.24,0.24,0.24,1],"metallicFactor":0,"roughnessFactor":{{roughness}}},
                "extensions":{"KHR_materials_anisotropy":{"anisotropyStrength":{{strength}},"anisotropyRotation":{{rotation}} } } }],
              "buffers":[{"byteLength":156,"uri":"{{name}}.bin"}],
              "bufferViews":[{"buffer":0,"byteLength":144},{"buffer":0,"byteOffset":144,"byteLength":12}],
              "accessors":[
                {"bufferView":0,"componentType":5126,"count":4,"type":"VEC3","min":[-1,-1,0],"max":[1,1,0]},
                {"bufferView":0,"byteOffset":48,"componentType":5126,"count":4,"type":"VEC2"},
                {"bufferView":0,"byteOffset":80,"componentType":5126,"count":4,"type":"VEC4"},
                {"bufferView":1,"componentType":5123,"count":6,"type":"SCALAR"}]
            }
            """));
    }
}
