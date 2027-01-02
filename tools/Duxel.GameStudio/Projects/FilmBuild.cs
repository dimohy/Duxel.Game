using System.Diagnostics;
using System.Text.Json;
using Duxel.Game.Content;
using StbImageSharp;

namespace Duxel.GameStudio.Projects;

internal sealed record FilmRun(string RunId, string Project, string Revision, FilmResult Result, string? ImagePath,
    string? MoviePath, string? SubtitlePath, string? MovieSha256, string? SubtitleSha256, long ElapsedMs,
    string? FrameHashesPath = null, string? FrameHashesSha256 = null, StudioBuild? Host = null);

internal static partial class PlayerCompiler
{
    // A film is a managed script for this Studio installation. Compile against its actual assemblies
    // so a local engine change is visible without publishing or restoring candidate packages.
    private static readonly string[] FilmLibraries =
    [
        "Duxel.Game", "Duxel.Game.Content", "Duxel.Core", "Duxel.App", "Duxel.Platform.Windows",
        "Duxel.Platform.Linux", "Duxel.Scenes", "Duxel.Vulkan", "FreeTypeSharp", "LibTessDotNet",
        "LibTessDotNet.Double", "Clipper2Lib", "Markdig", "SharpGLTF.Core", "StbImageSharp", "YamlDotNet",
        "Sdcb.SimdCodecs.Webp", "Sdcb.SimdCodecs.Abstractions", "System.IO.Hashing"
    ];

    public static async Task<FilmRun> FilmAsync(StudioWorkspace workspace, ProjectFiles files, FilmRequest request,
        string? sourceRun, int timeoutSeconds, CancellationToken token, Action<int, int>? progress = null)
    {
        if (!workspace.AllowCode) throw new InvalidOperationException("Film tools require --allow-code.");
        if (!files.Files.ContainsKey(FilmStarters.Script))
            throw new InvalidDataException($"Provide class Production : IFilmScript in {FilmStarters.Script}.");
        if (timeoutSeconds is < 1 or > 86400) throw new ArgumentOutOfRangeException(nameof(timeoutSeconds));
        if (request.Start < 0 || request.Count <= 0 || request.Poster < request.Start)
            throw new ArgumentException("Use a nonnegative start and poster, and a positive count.");
        if (request.Action != FilmAction.Preview && !OperatingSystem.IsWindowsVersionAtLeast(6, 2))
            throw new InvalidOperationException("MP4 export requires Windows Media Foundation. Use film_preview on this host.");
        var watch = Stopwatch.StartNew();
        string root = Directory.CreateDirectory(StudioWorkspace.Child(workspace.Output, "films")).FullName;
        string folder = Directory.CreateDirectory(StudioWorkspace.Child(root, files.Name)).FullName;
        var command = new List<string> { Path.Join("out", "Runner.dll") };
        if (request.Action == FilmAction.ReplaceAudio) command.Add(FullMovie(folder, files.Name, sourceRun));

        var temp = ProjectIO.CreateTempSubdirectoryIn(workspace.Output, "film-");
        string dir = temp.FullName;
        try
        {
            token.ThrowIfCancellationRequested();
            WriteBuildDefaults(dir);
            files.WriteTo(dir, ProjectPath.IsFilm);
            var lib = Directory.CreateDirectory(Path.Join(dir, "lib")).FullName;
            foreach (string name in FilmLibraries)
                File.Copy(Path.Join(AppContext.BaseDirectory, name + ".dll"), Path.Join(lib, name + ".dll"));
            File.WriteAllText(Path.Join(dir, "Runner.csproj"), Starters.Resource("film/Runner.csproj.txt"));
            File.WriteAllText(Path.Join(dir, "Entry.cs"), Starters.Resource("film/Entry.cs"));
            File.WriteAllBytes(Path.Join(dir, "request.json"), JsonSerializer.SerializeToUtf8Bytes(request));
            File.WriteAllText(Path.Join(dir, "plates.txt"), workspace.PlateRoot(files.Name));
            CheckBuild(dir, await ChildProcess.RunAsync("dotnet",
                ["build", "Runner.csproj", "-c", "Release", "-o", "out", "--nologo", "-v:q", "-m:4",
                 "-p:Utf8Output=true", "-clp:NoSummary;ForceNoAlign", "--disable-build-servers"], dir, 180, token));
            int previous = 0;
            void Progress(string line)
            {
                if (line.StartsWith("DUXEL_FRAME ", StringComparison.Ordinal) &&
                    line.Split(' ') is [_, var step, var length] &&
                    int.TryParse(step, out int done) && int.TryParse(length, out int total) &&
                    done > previous && done < total && (request.Count == null || request.Count == total))
                {
                    previous = done;
                    progress?.Invoke(done, total);
                }
            }
            var run = await ChildProcess.RunAsync("dotnet", command, dir, timeoutSeconds, token,
                progress == null ? null : Progress);
            if (run.Code != 0) throw new InvalidDataException($"Film failed ({run.Code}). {run.Output}");
            token.ThrowIfCancellationRequested();
            var report = JsonSerializer.Deserialize<FilmResult>(File.ReadAllBytes(StudioWorkspace.Child(dir, "result.json")))
                ?? throw new InvalidDataException("Missing film result.");
            if (report.Action != request.Action || report.Start != request.Start || report.Count <= 0 ||
                report.Count > report.Total - report.Start || request.Count is int count && count != report.Count)
                throw new InvalidDataException("Film result does not match the request.");
            string output = StudioWorkspace.Child(dir, "result");
            string id = Guid.NewGuid().ToString("N");
            string destination = StudioWorkspace.Child(folder, id);
            var keep = new HashSet<string>(StringComparer.Ordinal);
            string? Check(string name, bool present, out string? digest)
            {
                digest = null;
                if (!present) return null;
                var path = StudioWorkspace.Child(output, name);
                // A range between cues legitimately has an empty subtitle file.
                if (new FileInfo(path).Length == 0 && name != "movie.srt") throw new IOException($"Empty film output: {name}");
                if (name == "frame.png")
                {
                    using var png = File.OpenRead(path);
                    var image = ImageInfo.FromStream(png);
                    if (image?.Width != report.Width || image?.Height != report.Height)
                        throw new InvalidDataException("The poster dimensions do not match the film.");
                }
                else digest = Hash(path);
                keep.Add(name);
                return Path.Join(destination, name);
            }
            var image = Check("frame.png", request.Action != FilmAction.ReplaceAudio, out _);
            var movie = Check("movie.mp4", request.Action != FilmAction.Preview, out string? movieHash);
            var captions = Check("movie.srt", report.HasCaptions, out string? subtitleHash);
            var hashes = Check("frames.sha256", request.FrameHashes, out string? frameDigest);
            if (hashes != null)
            {
                int position = 0;
                foreach (var value in File.ReadLines(StudioWorkspace.Child(output, "frames.sha256")))
                {
                    if (position >= report.Count || value.Length != 64 || !value.All(char.IsAsciiHexDigit) ||
                        (report.Start + position == report.Poster && value != report.RgbaSha256))
                        throw new InvalidDataException("Invalid RGBA frame hash or inconsistent poster.");
                    ++position;
                }
                if (position != report.Count)
                    throw new InvalidDataException("Missing RGBA frame hashes.");
            }
            if (Directory.EnumerateFileSystemEntries(output).Any(p => !keep.Contains(Path.GetFileName(p))))
                throw new InvalidDataException("Unexpected files in film output.");
            var result = new FilmRun(id, files.Name, files.Revision, report, image, movie, captions,
                movieHash, subtitleHash, watch.ElapsedMilliseconds, hashes, frameDigest, HostBuild);
            File.WriteAllBytes(Path.Join(output, "render.json"), JsonSerializer.SerializeToUtf8Bytes(result, Json));
            // Only make a complete run visible, and only if its inputs still match the requested revision.
            workspace.Read(files.Name, files.Revision);
            token.ThrowIfCancellationRequested();
            ProjectIO.PublishDirectory(output, destination, token, () => workspace.Read(files.Name, files.Revision));
            progress?.Invoke(report.Count, report.Count);
            return result;
        }
        finally { await temp.DeleteWhenReleasedAsync(); }
    }

    private static string FullMovie(string parent, string project, string? runId)
    {
        if (!Guid.TryParseExact(runId, "N", out var id) || id.ToString("N") != runId)
            throw new ArgumentException("Supply the runId of a full render in this project.");
        var folder = StudioWorkspace.Child(parent, runId);
        var source = JsonSerializer.Deserialize<FilmRun>(File.ReadAllBytes(StudioWorkspace.Child(folder, "render.json")), Json);
        if (source == null || source.RunId != runId || source.Project != project ||
            source.Result.Action == FilmAction.Preview || source.Result.Count != source.Result.Total || source.Result.Start != 0)
            throw new InvalidDataException("A remix needs the full movie from the same project.");
        string movie = StudioWorkspace.Child(folder, "movie.mp4");
        string captions = StudioWorkspace.Child(folder, "movie.srt");
        if (Hash(movie) != source.MovieSha256 ||
            (File.Exists(captions) ? Hash(captions) : null) != source.SubtitleSha256)
            throw new InvalidDataException("The original movie or subtitles changed after rendering.");
        return movie;
    }
}
