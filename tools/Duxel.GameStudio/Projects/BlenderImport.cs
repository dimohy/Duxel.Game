using System.Text.Json;
using Duxel.Game;
using Duxel.Game.Content;
using StbImageSharp;

namespace Duxel.GameStudio.Projects;

internal sealed record BlenderRequest(string Input, string Destination, string Mode, int? First, int? Last, int Step,
    string? Camera, bool Replace, bool BakeColors = false, int TextureSize = 0, string? RenderQuality = null, bool Denoise = false);
internal sealed record BlenderScene(int First, int Last, int Step, int Frames, double FrameRate,
    int Width, int Height, string Version, string? Camera, FilmLightRig? Lighting = null, string? Background = null);

internal static class BlenderImport
{
    private static string? Executable()
    {
        var file = Environment.GetEnvironmentVariable("DUXEL_BLENDER");
        if (!string.IsNullOrWhiteSpace(file))
            return Path.IsPathFullyQualified(file) && File.Exists(file) ? file : null;
        string name = OperatingSystem.IsWindows() ? "blender.exe" : "blender";
        foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            if (Path.IsPathFullyQualified(dir) && File.Exists(Path.Join(dir, name))) return Path.Join(dir, name);
        return null;
    }

    public static bool Configured => Executable() != null;

    public static async Task<object> RunAsync(StudioWorkspace workspace, ProjectFiles files, BlenderRequest request,
        int seconds, CancellationToken token, Action<int, int>? progress = null)
    {
        if (!workspace.AllowCode) throw new InvalidOperationException("Blender requires --allow-code.");
        if (seconds is < 1 or > 86400) throw new ArgumentOutOfRangeException(nameof(seconds));
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Input);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Destination);
        const string prefix = "Film/Assets/";
        string input = prefix + request.Input, target = prefix + request.Destination;
        ProjectPath.Validate(input);
        ProjectPath.Validate(target);
        bool sequence = request.Mode == "sequence", plate = request.Mode == "plate";
        bool builder = (plate || request.Mode == "glb") && input.EndsWith(".py", StringComparison.OrdinalIgnoreCase);
        if (!(builder || input.EndsWith(".blend", StringComparison.OrdinalIgnoreCase)) || !files.Files.ContainsKey(input))
            throw new InvalidDataException("Use a .blend asset, or a trusted .py scene builder for glb and plate, relative to Film/Assets.");
        if (request.Mode is not ("glb" or "sequence" or "plate") || request.Step < 1 || request.Last < request.First)
            throw new ArgumentException("Use glb, sequence or plate, an inclusive frame range and a positive step.");
        if (request.TextureSize != 0 && (!request.BakeColors || request.TextureSize is not (256 or 512 or 1024 or 2048 or 4096)))
            throw new ArgumentException("Use bakeColors and a textureSize of 256, 512, 1024, 2048 or 4096 for a GLB.");
        if (request.BakeColors && request.Mode != "glb")
            throw new ArgumentException("bakeColors is only valid for a GLB.");
        if (request.RenderQuality != null && (!request.BakeColors || request.RenderQuality is not ("preview" or "film" or "reference")))
            throw new ArgumentException("GLB renderQuality requires bakeColors. Choose preview, film or reference.");
        if (request.Denoise)
        {
            if (!request.BakeColors || request.Mode != "glb")
                throw new ArgumentException("Denoising the model requires a baked GLB.");
            var oidn = Environment.GetEnvironmentVariable("DUXEL_OIDN");
            if (string.IsNullOrEmpty(oidn) || !Path.IsPathFullyQualified(oidn) || !File.Exists(oidn))
                throw new InvalidOperationException("Set DUXEL_OIDN to the Open Image Denoise 2 library in the Studio host.");
        }
        if (plate && request.First is int first && request.Last is int last && ((long)last - first) / request.Step >= FilmPlate.MaxFrames)
            throw new ArgumentException("The requested plate exceeds the frame limit.");
        if (sequence)
        {
            ProjectPath.Validate(target + "/000001.png");
            if (request.Replace || files.Files.Keys.Any(k => k.StartsWith(target + "/", StringComparison.OrdinalIgnoreCase)
                || string.Equals(k, target, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("Select a new sequence folder without replace.");
        }
        else
        {
            if (plate ? !target.EndsWith(".plate.json", StringComparison.OrdinalIgnoreCase) :
                !target.EndsWith(".glb", StringComparison.OrdinalIgnoreCase) || request.Camera != null || request.Step != 1)
                throw new ArgumentException("Use a .plate.json or .glb target. A GLB does not accept a camera or step.");
            if (files.Files.Keys.Any(k => string.Equals(k, target, StringComparison.OrdinalIgnoreCase)) &&
                (!request.Replace || !files.Files.ContainsKey(target)))
                throw new IOException("Choose a new target or specify the existing name and replace=true.");
        }
        files.Files.TryGetValue(target, out var existing);
        int maxFiles = ProjectFiles.MaxFiles - files.Files.Count + (existing == null ? 0 : 1);
        int maxBytes = ProjectFiles.MaxBytes - files.Files.Values.Sum(v => v.Length) + (existing?.Length ?? 0);
        if (maxFiles < 1 || maxBytes < 1) throw new InvalidDataException("No room for the import.");
        string blender = Executable() ?? throw new InvalidOperationException(
            "Set DUXEL_BLENDER to the absolute Blender executable (tested with 4.5 LTS), or add Blender to PATH.");
        var temp = ProjectIO.CreateTempSubdirectoryIn(workspace.Output, "blender-");
        try
        {
            token.ThrowIfCancellationRequested();
            string dir = temp.FullName;
            files.WriteTo(dir, path => path.StartsWith(prefix, StringComparison.Ordinal));
            string script = Path.Join(dir, "Blender.py");
            File.WriteAllText(script, Starters.Resource("film/Blender.py"));
            if (request.BakeColors)
                File.WriteAllText(Path.Join(dir, "BlenderMaterials.py"), Starters.Resource("film/BlenderMaterials.py"));
            File.WriteAllBytes(Path.Join(dir, "import.json"), JsonSerializer.SerializeToUtf8Bytes(new
            {
                request.Mode, request.First, request.Last, request.Step, request.Camera, request.BakeColors, request.TextureSize,
                builder = builder ? input : null, descriptorBytes = Math.Min(maxBytes, FilmPlate.MaxDescriptor),
                maxFiles = plate ? FilmPlate.MaxFrames : maxFiles,
                maxBytes = plate ? FilmPlate.MaxBytes : maxBytes
            }, JsonSerializerOptions.Web));
            var command = new List<string> { "--background", "--factory-startup", "--disable-autoexec", "--offline-mode" };
            if (!builder) command.Add(Path.Join(dir, input));
            command.AddRange(["--python-exit-code", "1", "--python", script]);
            int previous = 0;
            void Frame(string line)
            {
                if (line.StartsWith("DUXEL_PLATE ", StringComparison.Ordinal) &&
                    line.Split(' ') is [_, var step, var count] &&
                    int.TryParse(step, out int done) && int.TryParse(count, out int total) &&
                    previous < done && done < total)
                {
                    previous = done;
                    progress?.Invoke(done, total);
                }
            }
            var result = await ChildProcess.RunAsync(blender, command, dir, seconds, token, progress == null ? null : Frame);
            if (result.Code != 0) throw new InvalidDataException($"Blender failed ({result.Code}). {result.Output}");
            var scene = JsonSerializer.Deserialize<BlenderScene>(File.ReadAllBytes(StudioWorkspace.Child(dir, "source.json")),
                JsonSerializerOptions.Web) ?? throw new InvalidDataException("Missing Blender scene information.");
            var output = StudioWorkspace.Child(dir, "result");
            if (scene.Frames <= 0 || sequence && scene.Frames > maxFiles || plate &&
                (scene.Frames > FilmPlate.MaxFrames || !double.IsFinite(scene.FrameRate) ||
                 Math.Abs(scene.FrameRate - Math.Round(scene.FrameRate)) > 1e-5 || scene.FrameRate is < 1 or > 240))
                throw new InvalidDataException("Unexpected frame count from Blender.");
            var next = new Dictionary<string, byte[]>(files.Files, StringComparer.Ordinal);
            int bytes = 0;
            byte[] Read(string name)
            {
                token.ThrowIfCancellationRequested();
                using var stream = File.OpenRead(StudioWorkspace.Child(output, name));
                if (stream.Length == 0 || stream.Length > maxBytes - bytes)
                    throw new InvalidDataException("Empty output or project byte limit exceeded.");
                byte[] data = new byte[checked((int)stream.Length)];
                stream.ReadExactly(data);
                bytes += data.Length;
                return data;
            }
            object? model = null;
            int fps = Math.Clamp((int)Math.Round(scene.FrameRate), 1, 240);
            var shot = new FilmScene("Shot", 0, scene.Frames)
            {
                Blender = sequence ? null : new(request.Input, scene.First, scene.Last, scene.Step,
                    request.Camera, request.BakeColors, request.TextureSize, request.RenderQuality, request.Denoise)
            };
            FilmFormat? plateFormat = null;
            string? plateKey = null;
            Dictionary<string, FilmPanelKey[]>? anchors = null;
            if (plate)
            {
                plateFormat = new FilmFormat(scene.Width, scene.Height, fps, scene.Frames);
                string poses = Path.Join(dir, "anchors.json");
                if (File.Exists(poses))
                {
                    using var stream = File.OpenRead(StudioWorkspace.Child(dir, "anchors.json"));
                    if (stream.Length > FilmPlate.MaxDescriptor) throw new InvalidDataException("Oversized anchor file.");
                    byte[] data = new byte[(int)stream.Length];
                    stream.ReadExactly(data);
                    anchors = FilmPlate.ParseAnchors(data, scene.Frames);
                }
                var descriptor = FilmPlate.Describe(output, plateFormat, token, anchors);
                if (descriptor.Length > maxBytes) throw new InvalidDataException("No room for the plate descriptor.");
                next[target] = descriptor;
                plateKey = FilmPlate.Key(descriptor);
                bytes = descriptor.Length;
                shot = shot with { Plate = request.Destination };
            }
            else if (sequence)
            {
                for (int i = 1; i <= scene.Frames; i++)
                {
                    string name = FormattableString.Invariant($"{i:D6}.png");
                    var data = Read(name);
                    using var stream = new MemoryStream(data, false);
                    var info = ImageInfo.FromStream(stream);
                    if (info?.Width != scene.Width || info?.Height != scene.Height || info?.BitsPerChannel != 8)
                        throw new InvalidDataException($"Unexpected dimensions or bit depth for {name}.");
                    next.Add(target + "/" + name, data);
                }
                shot = shot with { Sequence = request.Destination, FirstImage = 1 };
            }
            else
            {
                var data = Read("scene.glb");
                using var stream = new MemoryStream(data, false);
                var gltf = GltfModel.Read(stream, null, displayColors: true);
                model = new { gltf.NodeCount, gltf.SkinCount, parts = gltf.Parts.Length,
                    morphParts = gltf.Parts.ToArray().Count(p => p.MorphTargetCount > 0),
                    cameras = gltf.Cameras.ToArray(), clips = gltf.Clips.ToArray() };
                next[target] = data;
                int index = Array.FindIndex(gltf.Cameras.ToArray(), c => c.Name == scene.Camera);
                var quality = request.RenderQuality ?? (request.TextureSize > 0 ? "film" : "preview");
                var lights = scene.Lighting;
                if (lights != null)
                    lights = quality switch
                    {
                        "film" => lights with { TraceShadows = true, AreaSamples = 12, IndirectSamples = 6 },
                        "reference" => lights with
                        {
                            TraceShadows = true, AreaSamples = 24, IndirectSamples = 12,
                            IndirectBounces = 3, GlossyReflections = true, StandardSrgb = true
                        },
                        _ => lights with { Subsurface = null }
                    };
                // Blender may leave unused material slots behind when exporting a subset of the scene.
                if (lights?.Subsurface is { Length: > 0 } profiles)
                {
                    var used = gltf.Parts.ToArray().Where(part => part.Material.Shader == Duxel.Core.UiMeshShader.Lit)
                        .Select(part => part.MaterialName).ToHashSet(StringComparer.Ordinal);
                    lights = lights with { Subsurface = profiles.Where(profile => used.Contains(profile.Material)).ToArray() };
                }
                int scale = quality switch { "reference" => 4, "film" => 3, _ => request.BakeColors ? 2 : 1 };
                long pixels = (long)scene.Width * scene.Height;
                while (scale > 1 && pixels * scale * scale > 40_000_000) --scale;
                if (request.Denoise)
                {
                    if (lights == null || scale < 2)
                        throw new InvalidDataException("Use at least one lamp and a canvas supporting supersampling for denoise.");
                    lights = lights with { Denoise = true, PixelFilter = lights.PixelFilter ?? "gaussian" };
                }
                shot = shot with { Model = request.Destination, Camera = index < 0 ? null : index,
                    Lighting = lights, Background = scene.Background ?? shot.Background,
                    Shadows = lights == null ? 0 : lights.TraceShadows ? 1 : .96f, Supersample = scale };
            }
            // The import never changes a timeline automatically. The caller can edit just one shot.
            var suggested = new { scene.Width, scene.Height, frameRate = fps, scene.Frames,
                scenes = new[] { new { shot.Name, shot.Start, shot.End, shot.Model, shot.Camera, shot.Sequence, shot.Plate, shot.FirstImage, shot.Blender,
                    shot.Lighting, shot.Background, shot.Supersample, shot.Shadows } } };
            var candidate = new ProjectFiles(files.Name, next);
            candidate.Validate();
            token.ThrowIfCancellationRequested();
            workspace.Read(files.Name, files.Revision);
            // The cache is immutable. Publish the descriptor only once the complete sequence exists.
            if (plateKey != null)
            {
                string root = Directory.CreateDirectory(workspace.PlateRoot(files.Name)).FullName;
                string destination = StudioWorkspace.Child(root, plateKey);
                if (Directory.Exists(destination))
                {
                    if (!FilmPlate.Describe(destination, plateFormat!, token, anchors).AsSpan().SequenceEqual(next[target]))
                        throw new InvalidDataException("The stored plate differs from its descriptor.");
                }
                else ProjectIO.PublishDirectory(output, destination, token, () => workspace.Read(files.Name, files.Revision));
            }
            var saved = workspace.Commit(files, candidate);
            if (sequence || plate) progress?.Invoke(scene.Frames, scene.Frames);
            var displays = anchors?.Select(kv => new
            {
                anchor = kv.Key, samples = kv.Value.Length, first = kv.Value[0].Frame, last = kv.Value[^1].Frame
            }).ToArray();
            return new { project = saved.Name, saved.Revision, input, destination = target, bytes, scene, model, plateKey, displays, suggested };
        }
        finally { await temp.DeleteWhenReleasedAsync(); }
    }
}
