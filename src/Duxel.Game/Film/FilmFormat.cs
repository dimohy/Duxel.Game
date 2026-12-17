using Duxel.Core;

namespace Duxel.Game;

/// <summary>Constant-rate video with 48 kHz stereo sound. Ranges throughout the film API exclude their end.</summary>
public sealed record FilmFormat
{
    public const int SampleRate = 48000;
    public int Width { get; }
    public int Height { get; }
    public int FrameRate { get; }
    public int TickRate { get; }
    public int Frames { get; }
    public long AudioFrames => AudioAt(Frames);
    public long Ticks => TicksAt(Frames);
    public double Duration => (double)Frames / FrameRate;

    public FilmFormat(int width, int height, int frameRate, int frames, int tickRate = 120)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        if ((long)width * height > Array.MaxLength / 4) throw new ArgumentOutOfRangeException(nameof(width));
        if (frameRate is < 1 or > 240) throw new ArgumentOutOfRangeException(nameof(frameRate));
        if (tickRate is < 1 or > 9600) throw new ArgumentOutOfRangeException(nameof(tickRate));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(frames);
        Width = width;
        Height = height;
        FrameRate = frameRate;
        TickRate = tickRate;
        Frames = frames;
    }

    public double SecondsAt(int frame) => (double)Boundary(frame) / FrameRate;
    public long TicksAt(int frame) => Boundary(frame) * TickRate / FrameRate;
    public long AudioAt(int frame) => Boundary(frame) * SampleRate / FrameRate;
    public long TimestampAt(int frame) => Boundary(frame) * TimeSpan.TicksPerSecond / FrameRate;

    public FilmTime At(int frame)
    {
        if ((uint)frame >= (uint)Frames) throw new ArgumentOutOfRangeException(nameof(frame));
        return new(this, frame);
    }

    internal void CheckRange(int start, int count)
    {
        if (start < 0 || count <= 0 || start > Frames - count)
            throw new ArgumentOutOfRangeException(nameof(count), "Select at least one frame within the film.");
    }

    private long Boundary(int frame) => (uint)frame <= (uint)Frames ? frame :
        throw new ArgumentOutOfRangeException(nameof(frame));
}

public readonly record struct FilmTime
{
    public FilmFormat Format { get; }
    public int Index { get; }
    internal FilmTime(FilmFormat format, int index) => (Format, Index) = (format, index);
    public double Seconds => Format.SecondsAt(Index);
    public long Timestamp => Format.TimestampAt(Index);
    public long Duration => Format.TimestampAt(Index + 1) - Timestamp;
    public long Tick => Format.TicksAt(Index);
    public long FirstSample => Format.AudioAt(Index);
    public int SampleCount => (int)(Format.AudioAt(Index + 1) - FirstSample);

    /// <summary>Exact periodic phase. Frame period returns to zero and is not part of the exported cycle.</summary>
    public double Phase(int period)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(period);
        return (double)(Index % period) / period;
    }
}

/// <summary>One synchronous output. Pixels and interleaved stereo samples are valid only until the sink returns.</summary>
public readonly ref struct FilmFrame
{
    public FilmTime Time { get; }
    public UiSurfaceView Image { get; }
    public ReadOnlySpan<float> Stereo { get; }
    public string PixelFormat => "RGBA8";
    internal FilmFrame(FilmTime time, UiSurfaceView image, ReadOnlySpan<float> stereo)
    {
        Time = time;
        Image = image;
        Stereo = stereo;
    }
}

public delegate void FilmSink(FilmFrame frame);

public sealed class FilmFrameException(int frame, Exception inner)
    : IOException($"Film frame {frame} failed: {inner.Message}", inner)
{
    public int Frame { get; } = frame;
}
