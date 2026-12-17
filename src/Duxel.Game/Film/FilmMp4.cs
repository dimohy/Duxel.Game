using System.Runtime.Versioning;
using Duxel.Core;

namespace Duxel.Game;

public sealed record FilmMp4Options(int VideoBitrate = 14_000_000, bool IncludeAudio = true)
{
    /// <summary>Quality-based variable bitrate, 1 through 100. When set, the encoder chooses the bitrate.</summary>
    public int? Quality { get; init; }
    /// <summary>Requested group of pictures size, in frames. A value of one requests independently decodable pictures.</summary>
    public int? KeyFrameInterval { get; init; }
}

public sealed partial class Film
{
    /// <summary>Default export settings for this timeline. Explicit SaveMp4 options take precedence.</summary>
    public FilmMp4Options Encoding { get; init; } = new();

    /// <summary>Save H.264 / BT.709 video and optional stereo AAC through Windows Media Foundation.
    /// Video and sound start at zero even when exporting a range. The observer receives absolute source positions.</summary>
    [SupportedOSPlatform("windows6.2")]
    public void SaveMp4(string path, int start = 0, int? count = null, FilmMp4Options? options = null,
        FilmSink? observer = null, CancellationToken cancellation = default)
    {
        RequireOriginals();
        var length = count ?? Format.Frames - start;
        Format.CheckRange(start, length);
        FilmMp4.Write(path, Format, options ?? Encoding, null, start, length, writer =>
        {
            Render(start, length, frame =>
            {
                writer.Write(frame);
                observer?.Invoke(frame);
            }, cancellation);
        }, cancellation);
    }
}

/// <summary>Windows MP4 operations. Neither operation starts a subprocess or requires an executable on PATH.</summary>
[SupportedOSPlatform("windows6.2")]
public static class FilmMp4
{
    /// <summary>Negotiate both media types and encode a short black/silent probe in the specified directory.
    /// Throws before rendering any scene if an encoder, requested format or writable destination is missing.</summary>
    public static void CheckSupport(string directory, FilmFormat format, FilmMp4Options? options = null)
    {
        var probe = Path.Combine(directory, $"probe-{Guid.NewGuid():N}.mp4");
        int count = Math.Min(format.Frames, 3);
        Write(probe, format, options ?? new(), null, 0, count, writer =>
        {
            var surface = new UiOffscreenSurface(format.Width, format.Height);
            surface.Clear(new UiColor(0, 0, 0));
            for (int i = 0; i < count; i++)
            {
                var time = format.At(i);
                writer.Write(new(time, surface.View, new float[time.SampleCount * 2]));
            }
        }, default, probeOnly: true);
    }

    /// <summary>Copy the compressed H.264 stream of a matching constant-rate film. Only the new mix is encoded.</summary>
    public static void ReplaceAudio(string source, string destination, FilmFormat format, FilmAudio audio,
        CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(format);
        ArgumentNullException.ThrowIfNull(audio);
        if (!File.Exists(source)) throw new FileNotFoundException("Missing source film.", source);
        audio.Validate(format.AudioFrames);
        Write(destination, format, new(), Path.GetFullPath(source), 0, format.Frames, writer =>
        {
            var buffer = new float[2 * ((FilmFormat.SampleRate + format.FrameRate - 1) / format.FrameRate)];
            for (int i = 0; i < format.Frames; i++)
            {
                cancellation.ThrowIfCancellationRequested();
                try
                {
                    var time = format.At(i);
                    var samples = buffer.AsSpan(0, 2 * time.SampleCount);
                    audio.Mix(time.FirstSample, samples);
                    writer.CopyVideo(i);
                    writer.WriteAudio(time, samples);
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    throw new FilmFrameException(i, error);
                }
            }
            writer.CheckVideoEnd();
        }, cancellation);
    }

    internal static void Write(string path, FilmFormat format, FilmMp4Options options, string? source, int start,
        int count, Action<MediaFoundationWriter> encode, CancellationToken cancellation, bool probeOnly = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(format);
        if ((format.Width & 1) != 0 || (format.Height & 1) != 0)
            throw new ArgumentException("NV12 video requires even width and height.", nameof(format));
        if (options.VideoBitrate <= 0) throw new ArgumentOutOfRangeException(nameof(options));
        if (options.Quality is < 1 or > 100 || options.KeyFrameInterval is <= 0)
            throw new ArgumentOutOfRangeException(nameof(options));
        if (!OperatingSystem.IsWindowsVersionAtLeast(6, 2))
            throw new PlatformNotSupportedException("MP4 export requires Windows Media Foundation with H.264 and AAC encoders.");
        cancellation.ThrowIfCancellationRequested();
        var output = Path.GetFullPath(path);
        if (!string.Equals(Path.GetExtension(output), ".mp4", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Specify an .mp4 path.", nameof(path));
        if (File.Exists(output)) throw new IOException($"Refusing to overwrite {output}.");
        var temporary = Path.Combine(Path.GetDirectoryName(output)!, $".duxel-{Guid.NewGuid():N}.mp4");
        using (File.Open(temporary, FileMode.CreateNew, FileAccess.Write)) { }
        try
        {
            using (var writer = new MediaFoundationWriter(temporary, format, options, source, start))
            {
                encode(writer);
                cancellation.ThrowIfCancellationRequested();
                try { writer.Finish(); }
                catch (Exception error) { throw new FilmFrameException(start + count - 1, error); }
            }
            cancellation.ThrowIfCancellationRequested();
            Mp4Timing.CheckAndTrim(temporary, format, count, options.IncludeAudio);
            if (!probeOnly) File.Move(temporary, output);
        }
        finally { File.Delete(temporary); }
    }
}
