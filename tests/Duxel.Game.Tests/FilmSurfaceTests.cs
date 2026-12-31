using System.Numerics;
using System.Runtime.InteropServices;
using Duxel.Core;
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
            Check(Channel(plain, 39, 48, 0) > Channel(hard, 39, 48, 0) + 20 &&
                Channel(plain, 39, 48, 0) == Channel(backdrop, 39, 48, 0),
                "A camera-only instance stays out of the ray tree even when the same mesh also casts shadows");
            Check(Channel(Render("plain", mapped), 39, 48, 0) == Channel(Render("backdrop", mapped), 39, 48, 0),
                "Camera-only nodes leave the shadow map and its bounds unchanged");
            var sky = rig with { IndirectSamples = 16, Environment = [1, 1, 1] };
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
        bool cameraOnly = false, bool cycles = false, float roughness = .26f)
    {
        Vector3[] positions = [new(-1, -1, 0), new(1, -1, 0), new(1, 1, 0), new(-1, 1, 0)];
        Vector2[] uv = [new(0, 0), new(1, 0), new(1, 1), new(0, 1)];
        Vector4[] tangents = [new(1, 0, 0, 1), new(1, 0, 0, 1), new(1, 0, 0, 1), new(1, 0, 0, 1)];
        ushort[] indices = [0, 1, 2, 0, 2, 3];
        File.WriteAllBytes(Path.Join(folder, name + ".bin"), [.. MemoryMarshal.AsBytes(positions.AsSpan()),
            .. MemoryMarshal.AsBytes(uv.AsSpan()), .. MemoryMarshal.AsBytes(tangents.AsSpan()), .. MemoryMarshal.AsBytes(indices.AsSpan())]);
        var blocker = shadow ? """,{"mesh":0,"translation":[1,0,1],"scale":[0.35,0.85,1]}""" : "";
        if (cameraOnly) blocker = blocker.Insert(2, "\"extras\":{\"duxelCameraOnly\":true},");
        var tangent = rotate ? ""","TANGENT":2""" : "";
        var extras = cycles ? "\"extras\":{\"duxelCyclesAnisotropy\":true}," : "";
        File.WriteAllText(Path.Join(folder, name + ".gltf"), FormattableString.Invariant($$"""
            {
              "asset":{"version":"2.0"}, "scene":0, "scenes":[{"nodes":[{{(shadow ? "0,1" : "0")}}]}],
              "nodes":[{"mesh":0}{{blocker}}],
              "extensionsUsed":["KHR_materials_anisotropy"],
              "meshes":[{"primitives":[{"attributes":{"POSITION":0,"TEXCOORD_0":1{{tangent}} },"indices":3,"material":0}]}],
              "materials":[{"name":"Tile",{{extras}}"pbrMetallicRoughness":{"baseColorFactor":[0.24,0.24,0.24,1],"metallicFactor":0,"roughnessFactor":{{roughness}}},
                "extensions":{"KHR_materials_anisotropy":{"anisotropyStrength":{{strength}},"anisotropyRotation":{{(rotate ? 1.5707963f : 0)}} } } }],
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
