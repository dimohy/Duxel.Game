namespace Duxel.Game;

[Flags]
public enum FilmBus { None = 0, Narration = 1, Music = 2, Effects = 4, All = Narration | Music | Effects }

/// <summary>Linear multiplier at a region-relative stereo sample frame, before fades.</summary>
public readonly record struct FilmGain(long Offset, float Level);

/// <summary>An immutable edit. Start, Length, FadeIn and FadeOut are measured in 48 kHz frames.
/// SourceStart is expressed at the clip's own rate. Overlap equal fades for a complementary crossfade.</summary>
public sealed class FilmRegion
{
    private readonly FilmGain[] _curve;
    public FilmBus Bus { get; }
    public SoundClip Clip { get; }
    public long Start { get; }
    public int SourceStart { get; }
    public long Length { get; }
    public long End => Start + Length;
    public long FadeIn { get; }
    public long FadeOut { get; }
    public float Gain { get; }
    /// <summary>Constant-power pan, -1 left to 1 right. Center preserves the original channel levels.</summary>
    public float Pan { get; }
    public ReadOnlySpan<FilmGain> Curve => _curve;

    public FilmRegion(FilmBus bus, SoundClip clip, long start = 0, int sourceStart = 0, long? length = null,
        float gain = 1, long fadeIn = 0, long fadeOut = 0, ReadOnlySpan<FilmGain> curve = default, float pan = 0)
    {
        ArgumentNullException.ThrowIfNull(clip);
        if (bus is not (FilmBus.Narration or FilmBus.Music or FilmBus.Effects)) throw new ArgumentOutOfRangeException(nameof(bus));
        if ((uint)sourceStart >= (uint)clip.Frames) throw new ArgumentOutOfRangeException(nameof(sourceStart));
        long available = ((long)(clip.Frames - sourceStart) * FilmFormat.SampleRate + clip.SampleRate - 1) / clip.SampleRate;
        long count = length ?? available;
        if (count <= 0 || count > available) throw new ArgumentOutOfRangeException(nameof(length));
        if (start < 0 || start > long.MaxValue - count) throw new ArgumentOutOfRangeException(nameof(start));
        if (fadeIn < 0 || fadeIn > count || fadeOut < 0 || fadeOut > count - fadeIn)
            throw new ArgumentOutOfRangeException(nameof(fadeIn), "Fades must fit within the region.");
        if (!float.IsFinite(gain) || gain < 0) throw new ArgumentOutOfRangeException(nameof(gain));
        if (!(pan is >= -1 and <= 1)) throw new ArgumentOutOfRangeException(nameof(pan));
        Pan = pan;
        long previous = -1;
        foreach (var point in curve)
        {
            if (point.Offset <= previous || point.Offset > count || point.Level < 0 || !float.IsFinite(point.Level * gain))
                throw new ArgumentException("Use increasing offsets within the region and finite, nonnegative gains.", nameof(curve));
            previous = point.Offset;
        }
        (Bus, Clip, Start, SourceStart, Length, Gain, FadeIn, FadeOut) =
            (bus, clip, start, sourceStart, count, gain, fadeIn, fadeOut);
        _curve = curve.ToArray();
    }

    internal void Add(Span<float> output, long first)
    {
        long from = Math.Max(first, Start);
        long to = Math.Min(first + output.Length / 2, End);
        if (from >= to) return;
        int channels = Clip.Channels;
        var leftGain = MathF.Sqrt(1 - Pan);
        var rightGain = MathF.Sqrt(1 + Pan);
        var data = Clip.Samples;
        int at = (int)(from - first) * 2;
        int segment = 0;
        if (_curve.Length != 0)
        {
            int index = Array.BinarySearch(_curve, new FilmGain(from - Start, 0), ByOffset);
            segment = index < 0 ? ~index : index;
        }
        for (long i = from - Start; i < to - Start; ++i)
        {
            // Derive the source position for every sample, including when a render begins inside the edit.
            long position = i * Clip.SampleRate;
            int frame = SourceStart + (int)(position / FilmFormat.SampleRate);
            int p = frame * channels;
            int q = Math.Min(frame + 1, Clip.Frames - 1) * channels;
            var f = (float)(position % FilmFormat.SampleRate) / FilmFormat.SampleRate;
            float volume = Gain;
            if (_curve.Length != 0)
            {
                while (segment < _curve.Length && i > _curve[segment].Offset) segment++;
                if (segment == 0) volume *= _curve[0].Level;
                else if (segment == _curve.Length) volume *= _curve[^1].Level;
                else
                {
                    var left = _curve[segment - 1];
                    var right = _curve[segment];
                    volume *= float.Lerp(left.Level, right.Level, (float)(i - left.Offset) / (right.Offset - left.Offset));
                }
            }
            if (i < FadeIn) volume *= Fade(i, FadeIn);
            if (i >= Length - FadeOut) volume *= Fade(Length - 1 - i, FadeOut);
            output[at++] += float.Lerp(data[p], data[q], f) * volume * leftGain;
            output[at++] += float.Lerp(data[p + channels - 1], data[q + channels - 1], f) * volume * rightGain;
        }
    }

    private static readonly IComparer<FilmGain> ByOffset = Comparer<FilmGain>.Create((a, b) => a.Offset.CompareTo(b.Offset));

    private static float Fade(long i, long count)
    {
        var t = count == 1 ? .5f : (float)i / (count - 1);
        var amplitude = MathF.Sin(t * MathF.PI * .5f);
        return amplitude * amplitude;
    }
}

/// <summary>Offline 48 kHz mixer. No device or playback cursor is required.</summary>
public sealed class FilmAudio
{
    private readonly FilmRegion[] _regions;
    public ReadOnlySpan<FilmRegion> Regions => _regions;
    public static FilmAudio Silence { get; } = new([]);

    public FilmAudio(params ReadOnlySpan<FilmRegion> regions)
    {
        foreach (var region in regions) ArgumentNullException.ThrowIfNull(region);
        _regions = regions.ToArray();
    }

    public FilmAudio Replace(FilmBus bus, params ReadOnlySpan<FilmRegion> replacement)
    {
        if (bus is not (FilmBus.Narration or FilmBus.Music or FilmBus.Effects)) throw new ArgumentOutOfRangeException(nameof(bus));
        foreach (var r in replacement)
            if (r?.Bus != bus) throw new ArgumentException("The replacement must belong to the selected bus.", nameof(replacement));
        return new([.. _regions.Where(r => r.Bus != bus), .. replacement]);
    }

    internal void Validate(long frames)
    {
        foreach (var region in _regions)
            if (region.End > frames) throw new ArgumentException($"{region.Bus} ends at {region.End}, past sample {frames}. Trim the region.");
    }

    /// <summary>Write complete stereo frames. Returns the absolute peak before limiting samples to [-1,1].</summary>
    public float Mix(long first, Span<float> stereo, FilmBus buses = FilmBus.All)
    {
        if ((buses & ~FilmBus.All) != 0) throw new ArgumentOutOfRangeException(nameof(buses));
        if (first < 0 || first > long.MaxValue - stereo.Length / 2) throw new ArgumentOutOfRangeException(nameof(first));
        if ((stereo.Length & 1) != 0) throw new ArgumentException("Expected complete stereo frames.", nameof(stereo));
        stereo.Clear();
        foreach (var region in _regions)
            if ((buses & region.Bus) != 0) region.Add(stereo, first);
        float peak = 0;
        foreach (ref float v in stereo)
        {
            if (!float.IsFinite(v)) throw new InvalidDataException("Non-finite audio mix.");
            peak = Math.Max(peak, Math.Abs(v));
            v = Math.Clamp(v, -1, 1);
        }
        return peak;
    }
}
