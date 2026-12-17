#if DUXEL_BROWSER
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.JavaScript;
#endif

namespace Duxel.Game;

/// <summary>Script-owned output for short PCM effects and moving ambience. Independent of voice capture.</summary>
public sealed partial class GameEffects : IDisposable
{
    private volatile bool _closed;
#if DUXEL_BROWSER
    private readonly int _device;
#else
    private readonly Dictionary<int, SoundClip> _clips = [];
    private readonly AudioMixer _mixer;
    private readonly GameAudioDevice? _device;
#endif

    public GameEffects(int capacity = 32)
    {
        if (capacity is < 1 or > 256) throw new ArgumentOutOfRangeException(nameof(capacity));
#if DUXEL_BROWSER
        _device = Open(capacity);
#else
        _mixer = new AudioMixer(capacity: capacity);
#if !DUXEL_PLAYER_VERIFICATION
        _device = new GameAudioDevice(_mixer);
#else
        _device = null;
        (_outputs ??= []).Add(new(this));
#endif
#endif
    }

#if DUXEL_PLAYER_VERIFICATION && !DUXEL_BROWSER
    // Studio's silent player has no device callback. Drain the same mixer on
    // the simulation thread, including fast-forwarded ticks and held loops.
    [ThreadStatic] private static List<WeakReference<GameEffects>>? _outputs;

    internal static void AdvanceAudio(GameTick tick)
    {
        if (_outputs is not { Count: > 0 } outputs) return;
        Span<float> scratch = stackalloc float[2048];
        for (int i = outputs.Count - 1; i >= 0; i--)
        {
            if (!outputs[i].TryGetTarget(out var output) || output._closed)
            {
                outputs.RemoveAt(i);
                continue;
            }
            var mixer = output._mixer;
            long slot = tick.Index % tick.Rate;
            long frames = (slot + 1) * mixer.SampleRate / tick.Rate - slot * mixer.SampleRate / tick.Rate;
            while (frames > 0)
            {
                int count = (int)Math.Min(frames, scratch.Length / 2);
                mixer.Mix(scratch[..(count * 2)]);
                frames -= count;
            }
        }
    }
#endif

    public bool Available => !_closed &&
#if DUXEL_BROWSER
        _device != 0;
#else
        _device?.Fault is null;
#endif

    public void Register(int id, SoundClip clip)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        ArgumentNullException.ThrowIfNull(clip);
        if (clip.SampleRate is < 8000 or > 96000) throw new ArgumentOutOfRangeException(nameof(clip));
#if DUXEL_BROWSER
        if (Available) Buffer(_device, id, clip.SampleRate, clip.Channels, MemoryMarshal.AsBytes(clip.Samples).ToArray());
#else
        lock (_clips) _clips[id] = clip;
#endif
    }

    public VoiceHandle Play(int id, float gain = 1, float pan = 0, float pitch = 1, bool loop = false)
    {
        Validate(gain, pan);
        if (pitch is not (>= .01f and <= 16)) throw new ArgumentOutOfRangeException(nameof(pitch));
        if (!Available) return default;
#if DUXEL_BROWSER
        return new(Start(_device, id, gain, pan, pitch, loop));
#else
        SoundClip? clip;
        lock (_clips) _clips.TryGetValue(id, out clip);
        return clip != null ? _mixer.Play(clip, gain, pan, pitch, loop) : default;
#endif
    }

    public bool SetMix(VoiceHandle handle, float gain, float pan = 0)
    {
        Validate(gain, pan);
        if (handle == default || !Available) return false;
#if DUXEL_BROWSER
        return Mix(_device, (int)handle.Id, gain, pan);
#else
        return _mixer.SetMix(handle, gain, pan);
#endif
    }

    public bool Stop(VoiceHandle handle)
    {
        if (handle == default || !Available) return false;
#if DUXEL_BROWSER
        return Halt(_device, (int)handle.Id);
#else
        return _mixer.Stop(handle);
#endif
    }

    private static void Validate(float gain, float pan)
    {
        if (gain is not (>= 0 and <= 1)) throw new ArgumentOutOfRangeException(nameof(gain));
        if (pan is not (>= -1 and <= 1)) throw new ArgumentOutOfRangeException(nameof(pan));
    }

    public void Dispose()
    {
        if (_closed) return;
        _closed = true;
#if DUXEL_BROWSER
        if (_device != 0) Close(_device);
#else
        _mixer.StopAll();
        _device?.Dispose();
        lock (_clips) _clips.Clear();
#endif
    }

#if DUXEL_BROWSER
    [JSImport("globalThis.duxelPlayer.effects.open")]
    private static partial int Open(int capacity);
    [JSImport("globalThis.duxelPlayer.effects.buffer")]
    private static partial void Buffer(int device, int key, int rate, int channels, byte[] samples);
    [JSImport("globalThis.duxelPlayer.effects.start")]
    private static partial int Start(int device, int key, float gain, float pan, float pitch, bool loop);
    [JSImport("globalThis.duxelPlayer.effects.mix")]
    private static partial bool Mix(int device, int handle, float gain, float pan);
    [JSImport("globalThis.duxelPlayer.effects.halt")]
    private static partial bool Halt(int device, int handle);
    [JSImport("globalThis.duxelPlayer.effects.close")]
    private static partial void Close(int device);
#endif
}
