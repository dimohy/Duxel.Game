using System.Text.Json;
using Duxel.Game;
using Duxel.Game.Content;

namespace Duxel.GameStudio.Projects;

/// <summary>A host-selected local sound provider. No executable, arguments or output paths
/// are taken from project files. Providers see a copy of Film/Assets, never the live project.</summary>
internal static class FilmPreparation
{
    private static string? Provider => Environment.GetEnvironmentVariable("DUXEL_FILM_PROVIDER") is string path &&
        Path.IsPathFullyQualified(path) && File.Exists(path) ? path : null;
    internal static bool Configured => Provider != null;

    public static async Task<object> RunAsync(StudioWorkspace workspace, ProjectFiles files, string operation,
        int seconds, CancellationToken token)
    {
        if (!workspace.AllowCode) throw new InvalidOperationException("Film preparation requires --allow-code.");
        if (operation is not ("voice" or "score" or "mix"))
            throw new ArgumentException("Choose voice, score or mix.");
        if (seconds is < 1 or > 86400) throw new ArgumentOutOfRangeException(nameof(seconds));
        string provider = Provider ?? throw new InvalidOperationException(
            "Set DUXEL_FILM_PROVIDER to the absolute path of your trusted sound provider before starting Studio.");
        const string prefix = "Film/Assets/";
        if (!files.Files.ContainsKey(FilmStarters.Document))
            throw new InvalidDataException("A film project is required.");
        var temp = ProjectIO.CreateTempSubdirectoryIn(workspace.Output, "prepare-");
        try
        {
            token.ThrowIfCancellationRequested();
            string dir = temp.FullName, input = Path.Join(dir, "Film", "Assets"), output = Path.Join(dir, "result");
            files.WriteTo(dir, path => path.StartsWith(prefix, StringComparison.Ordinal));
            Directory.CreateDirectory(output);
            var args = new List<string>();
            string exe = provider;
            if (provider.EndsWith(".py", StringComparison.OrdinalIgnoreCase))
            {
                exe = Environment.GetEnvironmentVariable("DUXEL_FILM_PYTHON") ?? "python";
                if (exe != "python" && !(Path.IsPathFullyQualified(exe) && File.Exists(exe)))
                    throw new InvalidDataException("Use an absolute interpreter path for DUXEL_FILM_PYTHON.");
                args.AddRange(["-B", "-X", "utf8", provider]);
            }
            args.AddRange(["--operation", operation, "--source", input, "--output", output]);
            var run = await ChildProcess.RunAsync(exe, args, dir, seconds, token);
            if (run.Code != 0) throw new InvalidDataException($"Film {operation} failed ({run.Code}). {run.Output}");
            token.ThrowIfCancellationRequested();
            StudioWorkspace.CheckEntry(output);
            var next = new Dictionary<string, byte[]>(files.Files, StringComparer.Ordinal);
            var returned = new List<string>();
            long bytes = next.Values.Sum(v => (long)v.Length);
            foreach (string entry in Directory.EnumerateFileSystemEntries(output))
            {
                token.ThrowIfCancellationRequested();
                StudioWorkspace.CheckEntry(entry);
                string name = Path.GetFileName(entry);
                string key = prefix + name;
                ProjectPath.Validate(key);
                if (!(name.EndsWith(".wav", StringComparison.OrdinalIgnoreCase) ||
                    name is "film.json" or "timing.json" or "sound.json" ||
                    operation == "mix" && name.EndsWith(".levels.json", StringComparison.Ordinal)) || !File.Exists(entry))
                    throw new InvalidDataException($"Unexpected sound provider output: {name}");
                using var stream = File.OpenRead(entry);
                bytes += stream.Length - (next.GetValueOrDefault(key)?.Length ?? 0);
                if (stream.Length == 0 || bytes > ProjectFiles.MaxBytes ||
                    next.Count == ProjectFiles.MaxFiles && !next.ContainsKey(key))
                    throw new InvalidDataException("Empty output or project size limit exceeded.");
                var data = new byte[checked((int)stream.Length)];
                stream.ReadExactly(data);
                if (FilmJsonText.IsAsset(key))
                {
                    var compact = FilmJsonText.Compact(data);
                    bytes += compact.Length - data.Length;
                    if (bytes > ProjectFiles.MaxBytes) throw new InvalidDataException("Project size limit exceeded.");
                    data = compact;
                }
                if (name == "film.json") _ = FilmProject.Parse(ProjectFiles.Utf8.GetString(data));
                else if (name.EndsWith(".levels.json", StringComparison.Ordinal)) _ = FilmEnvelope.Parse(data);
                else if (name.EndsWith(".json", StringComparison.Ordinal))
                {
                    using var document = JsonDocument.Parse(data);
                    if (document.RootElement.ValueKind != JsonValueKind.Object)
                        throw new InvalidDataException("Expected a JSON object.");
                }
                else _ = SoundClip.DecodeWave(data);
                next[key] = data;
                returned.Add(key);
            }
            if (operation == "mix" && returned.Contains(FilmStarters.Document))
            {
                var doc = FilmProject.Parse(ProjectFiles.Utf8.GetString(next[FilmStarters.Document]));
                // A mix may reuse every recording. Validate the proposed timeline with the
                // runtime decoder against the exact snapshot that will be committed.
                if (doc.Audio is not { Length: > 0 }) throw new InvalidDataException("The mix has no audio regions.");
                var format = new FilmFormat(doc.Width, doc.Height, doc.FrameRate, doc.Frames, doc.TickRate);
                var audio = FilmProject.ReadAudio(doc.Audio, name =>
                {
                    string key = prefix + name;
                    ProjectPath.Validate(key);
                    return next.TryGetValue(key, out var data) ? data :
                        throw new InvalidDataException($"Missing mix asset: {name}");
                });
                foreach (var region in audio.Regions)
                    if (region.End > format.AudioFrames) throw new InvalidDataException("A mix region extends past the film.");
            }
            else if (!returned.Any(path => path.EndsWith(".wav", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("The sound provider produced no WAV files.");
            var candidate = new ProjectFiles(files.Name, next);
            candidate.Validate();
            token.ThrowIfCancellationRequested();
            workspace.Read(files.Name, files.Revision);
            var saved = workspace.Commit(files, candidate);
            return new { project = saved.Name, saved.Revision, operation, files = saved.Manifest.Where(f => returned.Contains(f.Path)) };
        }
        finally { await temp.DeleteWhenReleasedAsync(); }
    }
}
