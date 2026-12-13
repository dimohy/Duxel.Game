using System.Buffers.Binary;

namespace Duxel.Game;

/// <summary>Immutable, interleaved PCM. The mixer resamples to the output rate when playing a voice.</summary>
public sealed class SoundClip
{
    private readonly float[] _samples;
    public ReadOnlySpan<float> Samples => _samples;
    public int SampleRate { get; }
    public int Channels { get; }
    public int Frames => _samples.Length / Channels;
    public double Duration => (double)Frames / SampleRate;

    public SoundClip(int sampleRate, int channels, ReadOnlySpan<float> samples)
        : this(sampleRate, channels, samples.ToArray()) { }

    private SoundClip(int sampleRate, int channels, float[] samples)
    {
        if (sampleRate is < 1000 or > 384000) throw new ArgumentOutOfRangeException(nameof(sampleRate));
        if (channels is not (1 or 2)) throw new ArgumentOutOfRangeException(nameof(channels));
        if (samples.Length == 0 || samples.Length % channels != 0) throw new ArgumentException("Supply complete PCM frames.", nameof(samples));
        foreach (var sample in samples)
            if (!float.IsFinite(sample)) throw new InvalidDataException("Non-finite PCM sample.");
        _samples = samples;
        Channels = channels;
        SampleRate = sampleRate;
    }

    public static SoundClip LoadWave(string path) => DecodeWave(File.ReadAllBytes(path));

    /// <summary>Decode little-endian RIFF WAV with mono/stereo 8/16/24/32-bit PCM or 32-bit IEEE float data.</summary>
    public static SoundClip DecodeWave(ReadOnlySpan<byte> bytes)
    {
        static uint U32(ReadOnlySpan<byte> s) => BinaryPrimitives.ReadUInt32LittleEndian(s);
        static int U16(ReadOnlySpan<byte> s) => BinaryPrimitives.ReadUInt16LittleEndian(s);
        if (bytes.Length < 12 || !bytes.StartsWith("RIFF"u8) || !bytes[8..].StartsWith("WAVE"u8) ||
            U32(bytes[4..]) != bytes.Length - 8) throw new InvalidDataException("Invalid RIFF/WAVE header or length.");
        ReadOnlySpan<byte> format = default, data = default;
        bool foundFormat = false, foundData = false;
        bytes = bytes[12..];
        while (!bytes.IsEmpty)
        {
            if (bytes.Length < 8 || U32(bytes[4..]) > bytes.Length - 8)
                throw new InvalidDataException("Truncated WAV chunk.");
            int length = (int)U32(bytes[4..]);
            if (bytes.StartsWith("fmt "u8))
            {
                if (foundFormat) throw new InvalidDataException("Duplicate WAV format.");
                foundFormat = true;
                format = bytes.Slice(8, length);
            }
            else if (bytes.StartsWith("data"u8))
            {
                if (foundData) throw new InvalidDataException("Duplicate WAV samples.");
                foundData = true;
                data = bytes.Slice(8, length);
            }
            bytes = bytes[(length + 8)..];
            if ((length & 1) != 0 && !bytes.IsEmpty) bytes = bytes[1..];
        }
        if (format.Length < 16 || data.IsEmpty) throw new InvalidDataException("Missing WAV format or samples.");
        int tag = U16(format), channels = U16(format[2..]), bits = U16(format[14..]);
        uint rate = U32(format[4..]);
        if (channels is not (1 or 2) || rate is < 1000 or > 384000 ||
            !(tag == 1 && bits is 8 or 16 or 24 or 32 || tag == 3 && bits == 32))
            throw new InvalidDataException("Unsupported WAV format.");
        int step = bits / 8, block = channels * step;
        if (U16(format[12..]) != block || U32(format[8..]) != rate * block || data.Length % block != 0)
            throw new InvalidDataException("Invalid WAV frame alignment or byte rate.");
        var values = new float[data.Length / step];
        for (int i = 0; i < values.Length; i++, data = data[step..])
        {
            values[i] = bits switch
            {
                8 => (data[0] - 128) / 128f,
                16 => BinaryPrimitives.ReadInt16LittleEndian(data) / 32768f,
                24 => (data[0] | data[1] << 8 | (sbyte)data[2] << 16) / 8388608f,
                32 when tag == 3 => BinaryPrimitives.ReadSingleLittleEndian(data),
                _ => BinaryPrimitives.ReadInt32LittleEndian(data) / 2147483648f
            };
        }
        return new((int)rate, channels, values);
    }
}

public sealed class SoundStore(AudioMixer mixer) : IDisposable
{
    private readonly Dictionary<string, SoundClip> _clips = new(OperatingSystem.IsWindows() ?
        StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private bool _disposed;
    public int Count => _clips.Count;

    public SoundClip Load(string path)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var full = Path.GetFullPath(path);
        if (!_clips.TryGetValue(full, out var clip)) _clips.Add(full, clip = SoundClip.LoadWave(full));
        return clip;
    }

    public bool Unload(string path)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_clips.Remove(Path.GetFullPath(path), out var clip)) return false;
        mixer.Stop(clip);
        return true;
    }

    public void Dispose()
    {
        if (_disposed) return;
        foreach (var clip in _clips.Values) mixer.Stop(clip);
        _clips.Clear();
        _disposed = true;
    }
}
