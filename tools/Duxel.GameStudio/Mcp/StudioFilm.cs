using System.ComponentModel;
using Duxel.Game;
using Duxel.Game.Content;
using Duxel.GameStudio.Projects;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;

namespace Duxel.GameStudio.Mcp;

internal sealed partial class StudioMcp
{
    [Description("""
        Create a new Studio project with an editable film. lantern is an illustrated walk, model shows
        the Blender rig and cameras, blank starts with a solid background. Use game_read and game_edit
        for Film/Scripts/*.cs and Film/Assets/film.json, or base64 for assets under Film/Assets/.
        """)]
    private CallToolResult CreateFilm(string project, string starter = "lantern") =>
        With(project, () => Describe(workspace.Create(FilmStarters.Create(project, starter)), [FilmStarters.Document]));

    [Description("""
        Sample a self-contained GLB in Film/Assets without executing project scripts. Supply exact, unique node names.
        Return positions[frame offset][node offset][x,y,z] in glTF scene coordinates (Y up, metres) before placement
        by the film script. First is a zero-based frame, clip=-1 is the rest pose. Non-looping playback holds its last key.
        Limit 16 nodes, 240 frames and 2048 positions per request.
        """)]
    private CallToolResult ProbeFilm(string project, string revision, string model, string[] nodes,
        int first = 0, int count = 1, int frameRate = 30, int clip = 0, bool loop = false) =>
        With(project, () =>
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(revision);
            string path = "Film/Assets/" + model;
            ProjectPath.Validate(path);
            if (!path.EndsWith(".glb", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Use a self-contained GLB under Film/Assets.");
            if (nodes is not { Length: >= 1 and <= 16 } || nodes.Any(n => string.IsNullOrWhiteSpace(n) || n.Length > 256)
                || nodes.Distinct(StringComparer.Ordinal).Count() != nodes.Length)
                throw new ArgumentException("Provide 1 to 16 distinct node names.");
            if (first < 0 || count is < 1 or > 240 || first > 10_000_000 - count ||
                frameRate is < 1 or > 240 || count * nodes.Length > 2048)
                throw new ArgumentOutOfRangeException(nameof(count), "Check frame range, rate and total sample count.");
            var files = workspace.Read(project, revision);
            if (!files.Files.TryGetValue(path, out var bytes) || !bytes.AsSpan().StartsWith("glTF"u8))
                throw new InvalidDataException($"Expected a binary glTF asset at {path}.");
            using var stream = new MemoryStream(bytes, writable: false);
            var scene = GltfModel.Read(stream, null, displayColors: true);
            var indices = nodes.Select(scene.FindNode).ToArray();
            var pose = scene.CreatePose();
            var positions = new float[count][][];
            for (int i = 0; i < count; ++i)
            {
                pose.Sample((float)(first + i) / frameRate, clip, loop);
                var row = positions[i] = new float[indices.Length][];
                for (int j = 0; j < indices.Length; ++j)
                {
                    var p = pose.NodeTransforms[indices[j]].Translation;
                    if (!float.IsFinite(p.X) || !float.IsFinite(p.Y) || !float.IsFinite(p.Z))
                        throw new InvalidDataException($"Invalid position at frame {first + i} for {nodes[j]}.");
                    row[j] = [p.X, p.Y, p.Z];
                }
            }
            return Reply(new { files.Revision, model, nodes, indices, first, count, frameRate, clip, loop, positions });
        });

    [Description("""
        Verify up to 240 plate frames of a named shot in Film/Assets/film.json. No script or Blender runs.
        first is zero-based within the shot. Each result includes the plate index (with firstImage),
        the verified file SHA-256 and the decoded RGBA SHA-256 over the shot background at source size,
        before upscaling, overlays and grading. Reads only this project's standard Studio plate store.
        """)]
    private CallToolResult ProbePlate(string project, string revision, string scene, int first = 0,
        int count = 1, CancellationToken cancellationToken = default) =>
        With(project, () =>
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(revision);
            ArgumentException.ThrowIfNullOrWhiteSpace(scene);
            if (first < 0 || count is < 1 or > 240)
                throw new ArgumentOutOfRangeException(nameof(count), "Use a nonnegative start and 1 to 240 frames.");
            var files = workspace.Read(project, revision);
            var plan = ProjectSession.ValidateTimeline(files.ReadText(FilmStarters.Document));
            var matches = plan.Scenes.Where(s => s.Name == scene).Take(2).ToArray();
            if (matches.Length != 1 || matches[0].Plate == null)
                throw new InvalidDataException("Select one named shot containing a plate.");
            var shot = matches[0];
            if (first > shot.End - shot.Start - count)
                throw new ArgumentOutOfRangeException(nameof(first), "The range extends past the selected shot.");
            string path = "Film/Assets/" + shot.Plate;
            ProjectPath.Validate(path);
            if (!files.Files.TryGetValue(path, out var bytes))
                throw new InvalidDataException($"Bake {scene} first. Missing {path}.");
            var source = FilmPlate.ReadFormat(bytes);
            var target = new FilmFormat(plan.Width, plan.Height, plan.FrameRate, plan.Frames, plan.TickRate);
            FilmPlate.ValidateShot(shot, source, target, allowProxyPlates: true);
            if ((long)source.Width * source.Height > 40_000_000)
                throw new InvalidDataException("Read-only plate inspection supports up to 40 megapixels per frame.");
            var frames = FilmPlate.Probe(workspace.PlateRoot(project), bytes, shot.FirstImage + first, count,
                FilmProject.Color(shot.Background), cancellationToken);
            return Reply(new
            {
                files.Revision, scene, first, count, timelineFirst = shot.Start + first, plateKey = FilmPlate.Key(bytes),
                source.Width, source.Height, source.FrameRate, shot.Background, proxy = source.Width != target.Width, frames
            });
        });

    [Description("""
        Run the operator-configured local DUXEL_FILM_PROVIDER on a copy of the trusted film assets.
        operation=voice prepares speech and cue timing, score prepares the instrumental, mix prepares
        audio for editing and export. Updates the project revision only after checking the returned files.
        """)]
    private Task<CallToolResult> PrepareFilm(string project, string revision, string operation,
        int timeoutSeconds = 7200, CancellationToken cancellationToken = default) =>
        Run(project, revision, async files => Reply(await FilmPreparation.RunAsync(workspace, files,
            operation, timeoutSeconds, cancellationToken)));

    [Description("""
        Compile the trusted film revision and return the PNG and pixel hash of one zero-based frame.
        Set allowProxyPlates=true to upscale smaller plates of identical aspect ratio and frame rate
        under native-size text and diagrams. Check result.usesProxyPlates. Movie export requires originals.
        """)]
    private Task<CallToolResult> PreviewFilm(string project, string revision, int frame = 0,
        int timeoutSeconds = 180, bool allowProxyPlates = false, CancellationToken cancellationToken = default) =>
        Film(project, revision, new(FilmAction.Preview, frame) { AllowProxyPlates = allowProxyPlates },
            null, timeoutSeconds, cancellationToken);

    [Description("""
        Save a local H.264 MP4, poster and any SRT. Windows Media Foundation required. Omit start and count
        for a complete movie. Frame numbers are absolute, zero-based. Poster must lie in the rendered range.
        Use frameHashes=true for frames.sha256 with one SHA-256 per raw RGBA8 frame, starting at start.
        Store the returned runId to replace sound later. Each run uses a new directory.
        """)]
    private Task<CallToolResult> RenderFilm(string project, string revision, IProgress<ProgressNotificationValue> progress,
        int start = 0, int? count = null,
        int? poster = null, bool frameHashes = false, int timeoutSeconds = 7200, CancellationToken cancellationToken = default) =>
        Film(project, revision, new(FilmAction.Render, start, count, poster) { FrameHashes = frameHashes },
            null, timeoutSeconds, cancellationToken,
            (done, total) => progress.Report(new() { Progress = done, Total = total, Message = $"{done}/{total} frames" }));

    [Description("""
        Write a new local MP4 with the current audio mix and the original video samples and subtitles.
        Supply the runId of a complete render in this project. Frame size, rate and duration must match.
        """)]
    private Task<CallToolResult> ReplaceAudio(string project, string revision, string runId,
        int timeoutSeconds = 600, CancellationToken cancellationToken = default) =>
        Film(project, revision, new(FilmAction.ReplaceAudio), runId, timeoutSeconds, cancellationToken);

    private Task<CallToolResult> Film(string project, string revision, FilmRequest request, string? source,
        int seconds, CancellationToken token, Action<int, int>? progress = null) => Run(project, revision, async files =>
    {
        var result = await PlayerCompiler.FilmAsync(workspace, files, request, source, seconds, token, progress);
        return Reply(result, image: result.ImagePath);
    });

    [Description("""
        Use locally installed Blender on a trusted .blend input. Both paths are relative to Film/Assets.
        mode=glb exports a skinned scene and cameras to a .glb destination. mode=sequence renders one PNG per
        sampled frame into a new folder. first and last are inclusive Blender frames. step defaults to 1.
        mode=plate renders a long sequence on disk and stores its small .plate.json descriptor in the project.
        GLB and plate accept a trusted .py asset that builds the Blender scene. This executes code on the host.
        For GLB, set bakeColors=true to sample opaque procedural pigments with Cycles and copy stationary lamps.
        Set textureSize to 256, 512, 1024, 2048 or 4096 to bake a shared color and tangent-normal atlas.
        Tag hero meshes with the duxelDetail custom property to reserve atlas space for them. The remaining
        procedural materials use triangle corner colors. Set duxelKeepMaterial on UV-mapped meshes to retain
        their original texture slots. For baked GLB suggestions, renderQuality=preview uses
        shadow maps. film traces shadows and one diffuse bounce. reference increases the sample count.
        With a texture atlas the default is film. Without an atlas the default is preview.
        With a local DUXEL_OIDN runtime, denoise=true filters the engine's own color, albedo and normal passes.
        A plate builder can define duxel_frame(scene, frame) for checked animation updates.
        To track displays in a plate, tag an object with duxelPanel (name), duxelCorners (four local XYZ
        corners, TL TR BR BL) and optionally animate duxelVisible. Use a seekable builder. Each display
        appears in displays. Use its anchor in scenes[].panels[] instead of manual keys.
        camera is optional for sequence and plate. Set replace=true only to update an existing GLB or descriptor.
        Source files are preserved. Returns the new revision and a suggested timeline for game_edit.
        """)]
    private Task<CallToolResult> Blender(string project, string revision, string input, string destination,
        IProgress<ProgressNotificationValue> progress,
        string mode = "glb", int? first = null, int? last = null, int step = 1, string? camera = null,
        bool replace = false, bool bakeColors = false, int textureSize = 0, string? renderQuality = null, bool denoise = false,
        int timeoutSeconds = 3600, CancellationToken cancellationToken = default) =>
        Run(project, revision, async files => Reply(await BlenderImport.RunAsync(workspace, files,
            new(input, destination, mode, first, last, step, camera, replace, bakeColors, textureSize, renderQuality, denoise), timeoutSeconds, cancellationToken,
            (done, total) => progress.Report(new() { Progress = done, Total = total, Message = $"{done}/{total} PNGs" }))));
}
