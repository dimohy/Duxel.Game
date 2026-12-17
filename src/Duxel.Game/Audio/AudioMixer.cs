namespace Duxel.Game;

public enum AudioBus { Effects, Music }
public readonly record struct VoiceHandle(long Id);

/// <summary>Bounded stereo mixer. Calls from update and audio threads are serialized per audio block.</summary>
public sealed class AudioMixer
{
    private struct Voice
    {
        internal VoiceHandle Handle;
        internal SoundClip? Clip;
        internal double Position, Step;
        internal float Left, Right, TargetLeft, TargetRight;
        internal int Ramp;
        internal bool Loop;
        internal AudioBus Bus;
    }

    private readonly Voice[] _voices;
    private readonly object _gate = new();
    private long _next;
    private float _effects = 1, _music = 1, _master = 1;
    private bool _paused;

    public AudioMixer(int sampleRate = 48000, int capacity = 32)
    {
        if (sampleRate is < 8000 or > 192000) throw new ArgumentOutOfRangeException(nameof(sampleRate));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        SampleRate = sampleRate;
        _voices = new Voice[capacity];
    }

    public int SampleRate { get; }
    public bool Paused { get { lock (_gate) return _paused; } set { lock (_gate) _paused = value; } }
    public float MasterGain { get { lock (_gate) return _master; } set { lock (_gate) _master = Gain(value); } }
    public float MusicGain { get { lock (_gate) return _music; } set { lock (_gate) _music = Gain(value); } }
    public float EffectsGain { get { lock (_gate) return _effects; } set { lock (_gate) _effects = Gain(value); } }
    public int PlayingCount
    {
        get
        {
            lock (_gate)
            {
                int total = 0;
                foreach (ref var voice in _voices.AsSpan()) if (voice.Clip != null) total++;
                return total;
            }
        }
    }

    private static float Gain(float value) => value is >= 0 and <= 1 ? value : throw new ArgumentOutOfRangeException(nameof(value));

    /// <summary>Returns a default handle when all voice slots are occupied.</summary>
    public VoiceHandle Play(SoundClip clip, float gain = 1, float pan = 0, float pitch = 1,
        bool loop = false, AudioBus bus = AudioBus.Effects)
    {
        ArgumentNullException.ThrowIfNull(clip);
        Gain(gain);
        if (pan is not (>= -1 and <= 1)) throw new ArgumentOutOfRangeException(nameof(pan));
        if (pitch is not (>= .01f and <= 16)) throw new ArgumentOutOfRangeException(nameof(pitch));
        if (!Enum.IsDefined(bus)) throw new ArgumentOutOfRangeException(nameof(bus));
        lock (_gate)
        {
            foreach (ref var voice in _voices.AsSpan())
            {
                if (voice.Clip != null) continue;
                var id = new VoiceHandle(++_next);
                voice = new()
                {
                    Handle = id, Clip = clip, Step = (double)clip.SampleRate / SampleRate * pitch,
                    Left = gain * (1 - MathF.Max(pan, 0)), Right = gain * (1 + MathF.Min(pan, 0)),
                    Loop = loop, Bus = bus
                };
                return id;
            }
            return default;
        }
    }

    /// <summary>Change an active source without restarting its loop. Ramp over 20 ms to avoid clicks.</summary>
    public bool SetMix(VoiceHandle handle, float gain, float pan = 0)
    {
        Gain(gain);
        if (pan is not (>= -1 and <= 1)) throw new ArgumentOutOfRangeException(nameof(pan));
        if (handle == default) return false;
        lock (_gate)
            foreach (ref var v in _voices.AsSpan())
                if (v.Handle == handle)
                {
                    v.TargetLeft = gain * (1 - MathF.Max(0, pan));
                    v.TargetRight = gain * (1 + MathF.Min(0, pan));
                    v.Ramp = SampleRate / 50;
                    return true;
                }
        return false;
    }

    public bool Stop(VoiceHandle handle)
    {
        if (handle == default) return false;
        lock (_gate)
            foreach (ref var v in _voices.AsSpan())
                if (v.Handle == handle) { v = default; return true; }
        return false;
    }

    public void Stop(SoundClip clip)
    {
        lock (_gate)
            foreach (ref var v in _voices.AsSpan()) if (ReferenceEquals(v.Clip, clip)) v = default;
    }

    public void StopAll() { lock (_gate) Array.Clear(_voices); }

    /// <summary>Write interleaved stereo frames, clipped to [-1, 1]. Does not allocate.</summary>
    public void Mix(Span<float> destination)
    {
        if ((destination.Length & 1) != 0) throw new ArgumentException("Use stereo frame pairs.", nameof(destination));
        destination.Clear();
        lock (_gate)
        {
            if (_paused) return;
            foreach (ref var v in _voices.AsSpan())
            {
                if (v.Clip is not { } clip) continue;
                var samples = clip.Samples;
                int channels = clip.Channels, frames = clip.Frames;
                float gain = _master * (v.Bus == AudioBus.Music ? _music : _effects);
                for (int i = 0; i < destination.Length; i += 2)
                {
                    if (v.Ramp > 0)
                    {
                        v.Left += (v.TargetLeft - v.Left) / v.Ramp;
                        v.Right += (v.TargetRight - v.Right) / v.Ramp;
                        --v.Ramp;
                    }
                    int frame = (int)v.Position;
                    int next = frame + 1 == frames ? v.Loop ? 0 : frame : frame + 1;
                    int a = frame * channels, b = next * channels, r = channels - 1;
                    float t = (float)(v.Position - frame);
                    destination[i] += (samples[a] * (1 - t) + samples[b] * t) * (gain * v.Left);
                    destination[i + 1] += (samples[a + r] * (1 - t) + samples[b + r] * t) * (gain * v.Right);
                    v.Position += v.Step;
                    if (v.Position < frames) continue;
                    if (!v.Loop) { v = default; break; }
                    v.Position %= frames;
                }
            }
            for (int i = 0; i < destination.Length; i++) destination[i] = Math.Clamp(destination[i], -1, 1);
        }
    }
}
