using Duxel.Game;
using Duxel.Game.Content;

namespace Duxel.GameStudio;

/// <summary>Synthesized notes keep the built-in games usable without downloaded media.</summary>
public sealed class StudioSound : IDisposable
{
    private const int Rate = 24000;
    private readonly Dictionary<string, SoundClip> _effects = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SoundClip> _files = new(StringComparer.Ordinal);
    private readonly SoundStore _store;
    private GameAudioDevice? _device;
    private readonly bool _output;
    public AudioMixer Mixer { get; } = new() { MusicGain = .23f, EffectsGain = .52f };
    public Exception? Fault => _device?.Fault;

    public StudioSound(bool output)
    {
        _output = output;
        _store = new(Mixer);
        _effects.Add("Chime", Phrase([72, 79], .105f, false));
        _effects.Add("Win", Phrase([60, 64, 67, 72, 76, 79, 84], .105f, false));
        _effects.Add("Bounce", Phrase([45], .06f, false));
        _effects.Add("Build", Phrase([55, 62], .07f, false));
        _effects.Add("Lose", Phrase([55, 53, 50, 43], .15f, false));
    }

    public void Start(StudioGame game, string folder)
    {
        Stop();
        _folder = folder;
        try
        {
            foreach (var node in game.Document.Entities)
            {
                if (node.Sound is not { } name || _files.ContainsKey(name) || _effects.ContainsKey(name)) continue;
                var path = Path.GetFullPath(name, folder);
                _files.Add(name, _store.Load(path));
            }
        }
        catch { Stop(); throw; }
        game.Sound = Play;
        if (!_effects.TryGetValue("Score", out var score))
        {
            score = Phrase([60, 67, 72, 0, 69, 64, 62, 0, 57, 64, 69, 72, 76, 0, 72, 67,
                53, 60, 65, 69, 72, 67, 65, 0, 55, 62, 67, 71, 74, 0, 67, 62], .32f, true);
            _effects.Add("Score", score);
        }
        Mixer.Paused = false;
        Mixer.Play(score, loop: true, bus: AudioBus.Music);
        if (_output) _device ??= new(Mixer);
    }

    private string? _folder;

    public void Play(string sound, float pitch)
    {
        if (!_effects.TryGetValue(sound, out var clip) && !_files.TryGetValue(sound, out clip))
            throw new InvalidDataException("Unknown sound: " + sound);
        Mixer.Play(clip, pitch: Math.Clamp(pitch, .25f, 4f));
    }

    public void Stop()
    {
        Mixer.StopAll();
        if (_folder != null)
            foreach (string name in _files.Keys) _store.Unload(Path.GetFullPath(name, _folder));
        _files.Clear();
        _folder = null;
        _device?.Dispose();
        _device = null;
    }

    private static SoundClip Phrase(int[] notes, float beat, bool loop)
    {
        int step = (int)(Rate * beat);
        float[] samples = new float[step * notes.Length + (loop ? 0 : Rate / 3)];
        for (int n = 0; n < notes.Length; n++)
        {
            if (notes[n] == 0) continue;
            double angular = Math.Tau * 440 * Math.Pow(2, (notes[n] - 69) / 12d);
            for (int i = 0; i < step + Rate / 3; i++)
            {
                double t = (double)i / Rate, a = angular * t;
                double envelope = Math.Min(1, t * 140) * Math.Exp(-(loop ? 6 : 14) * t);
                double wave = Math.Sin(a) + Math.Sin(a * 2) * .24 + Math.Sin(a * 3) * .075;
                if (loop && n % 4 == 0) wave += Math.Sin(a / 2) * .68;
                samples[(n * step + i) % samples.Length] += (float)(wave * envelope * .26);
            }
        }
        return new SoundClip(Rate, 1, samples);
    }

    public void Dispose()
    {
        Stop();
        _store.Dispose();
    }
}
