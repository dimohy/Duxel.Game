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
            bool active = false;
            foreach (ref var v in _voices.AsSpan())
            {
                if (v.Clip is not { } clip) continue;
                active = true;
                var samples = clip.Samples;
                int channels = clip.Channels, frames = clip.Frames;
                float gain = _master * (v.Bus == AudioBus.Music ? _music : _effects);
                // Keep the per-frame state out of the voice array. The gains are constant once a ramp has finished.
                double position = v.Position, step = v.Step;
                float left = v.Left, right = v.Right;
                int ramp = v.Ramp;
                bool loop = v.Loop, ended = false;
                for (int i = 0; i < destination.Length && !ended;)
                {
                    int end = destination.Length;
                    if (ramp > 0)
                    {
                        left += (v.TargetLeft - left) / ramp;
                        right += (v.TargetRight - right) / ramp;
                        --ramp;
                        end = i + 2;
                    }
                    float gainLeft = gain * left, gainRight = gain * right;
                    for (; i < end; i += 2)
                    {
                        int frame = (int)position;
                        int next = frame + 1 == frames ? loop ? 0 : frame : frame + 1;
                        float t = (float)(position - frame);
                        if (channels == 1)
                        {
                            float sample = samples[frame] * (1 - t) + samples[next] * t;
                            destination[i] += sample * gainLeft;
                            destination[i + 1] += sample * gainRight;
                        }
                        else
                        {
                            int a = frame * 2, b = next * 2;
                            destination[i] += (samples[a] * (1 - t) + samples[b] * t) * gainLeft;
                            destination[i + 1] += (samples[a + 1] * (1 - t) + samples[b + 1] * t) * gainRight;
                        }
                        position += step;
                        if (position < frames) continue;
                        if (!loop)
                        {
                            ended = true;
                            break;
                        }
                        position %= frames;
                    }
                }
                if (ended)
                {
                    v = default;
                    continue;
                }
                v.Position = position;
                v.Left = left;
                v.Right = right;
                v.Ramp = ramp;
            }
            if (!active) return;
            for (int i = 0; i < destination.Length; i++) destination[i] = Math.Clamp(destination[i], -1, 1);
        }
    }
}
