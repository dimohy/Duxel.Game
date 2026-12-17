using System.Security.Cryptography;
using Duxel.App;
using Duxel.Core;

namespace Duxel.Game.Content;

public enum FilmAction { Preview, Render, ReplaceAudio }

/// <summary>All frame numbers, including Poster, are absolute and zero-based.</summary>
public sealed record FilmRequest(FilmAction Action, int Start = 0, int? Count = null, int? Poster = null)
{
    /// <summary>For render requests, write SHA-256 per uncompressed RGBA frame in chronological order.</summary>
    public bool FrameHashes { get; init; }
    /// <summary>Enable same-aspect lower-resolution plates for a preview request.</summary>
    public bool AllowProxyPlates { get; init; }
}

public sealed record FilmResult(FilmAction Action, int Width, int Height, int FrameRate, int Total,
    int Start, int Count, int? Poster, string? RgbaSha256, long AudioFrames, bool HasCaptions)
{
    public bool UsesProxyPlates { get; init; }
}

/// <summary>Common export for Studio and the command-line sample. Use a new directory per run.</summary>
public static class FilmExport
{
    public static FilmResult Run(Film film, FilmRequest request, string directory, string? sourceMovie = null,
        CancellationToken cancellation = default, Action<int, int>? frameWritten = null)
    {
        ArgumentNullException.ThrowIfNull(film);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        var format = film.Format;
        var action = request.Action;
        if (request.AllowProxyPlates && action != FilmAction.Preview)
            throw new ArgumentException("Lower-resolution plates require a preview request.", nameof(request));
        if (film.UsesProxyPlates && !request.AllowProxyPlates)
            throw new InvalidOperationException("To review lower-resolution plates, choose an explicit proxy preview.");
        int start = request.Start;
        if ((uint)start >= format.Frames) throw new ArgumentOutOfRangeException(nameof(request.Start));
        int count = request.Count ?? (action == FilmAction.Preview ? 1 : format.Frames - start);
        if (request.FrameHashes && action != FilmAction.Render)
            throw new ArgumentException("Frame hashes require a video render.");
        if (!Enum.IsDefined(action) || count < 1 || count > format.Frames - start ||
            action == FilmAction.Preview && count != 1 ||
            action == FilmAction.ReplaceAudio && (start != 0 || count != format.Frames || request.Poster != null))
            throw new ArgumentException("Choose one preview frame, a valid render range, or the entire film for remixing.");
        if (request.Poster is int frame && (frame < start || frame >= start + count))
            throw new ArgumentException("The poster must be inside the selected range.");
        if (action == FilmAction.ReplaceAudio && !File.Exists(sourceMovie))
            throw new FileNotFoundException("Supply the previous full render.", sourceMovie);
        cancellation.ThrowIfCancellationRequested();
        Directory.CreateDirectory(directory);
        if (Directory.EnumerateFileSystemEntries(directory).Any())
            throw new IOException("Choose a new or empty film output directory.");
        string Output(string name) => Path.Join(directory, name);
        int? poster = action == FilmAction.ReplaceAudio ? null : request.Poster ?? start;
        UiImageData? image = null;
        bool sound = action == FilmAction.ReplaceAudio || action == FilmAction.Render && film.Encoding.IncludeAudio;
        if (action == FilmAction.Preview) image = film.Preview(start, cancellation);
        else if (!OperatingSystem.IsWindowsVersionAtLeast(6, 2))
            throw new PlatformNotSupportedException("MP4 export requires Windows Media Foundation. Use Preview on this host.");
        else if (action == FilmAction.ReplaceAudio)
            FilmMp4.ReplaceAudio(sourceMovie!, Output("movie.mp4"), format, film.Audio, cancellation);
        else
        {
            FilmMp4.CheckSupport(directory, format, film.Encoding);
            using var hashes = request.FrameHashes ? File.CreateText(Output("frames.sha256")) : null;
            film.SaveMp4(Output("movie.mp4"), start, count, observer: f =>
            {
                hashes?.WriteLine(Convert.ToHexString(SHA256.HashData(f.Image.RgbaPixels)));
                if (f.Time.Index == poster) image = f.Image.Snapshot();
                frameWritten?.Invoke(f.Time.Index - start + 1, count);
            }, cancellation: cancellation);
        }
        string? hash = null;
        if (image is { } still)
        {
            DuxelFrameCapture.SavePng(Output("frame.png"), still);
            hash = Convert.ToHexString(SHA256.HashData(still.RgbaPixels));
        }
        // A remix keeps its source pictures and subtitle sidecar, even if the current project changed.
        bool captions = false;
        if (action == FilmAction.Render && film.Captions != null)
        {
            film.Captions.SaveSrt(Output("movie.srt"), start, count);
            captions = true;
        }
        else if (action == FilmAction.ReplaceAudio && File.Exists(Path.ChangeExtension(sourceMovie, ".srt")))
        {
            File.Copy(Path.ChangeExtension(sourceMovie!, ".srt"), Output("movie.srt"));
            captions = true;
        }
        return new(action, format.Width, format.Height, format.FrameRate, format.Frames,
            start, count, poster, hash, sound ? format.AudioAt(start + count) - format.AudioAt(start) : 0, captions)
        {
            UsesProxyPlates = film.UsesProxyPlates
        };
    }
}
