using Duxel.Game;
using Duxel.GameStudio;

internal static partial class Program
{
    private static byte[] Wave(ushort format, ushort width, ReadOnlySpan<byte> samples)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write("RIFF"u8);
        writer.Write(36 + samples.Length + samples.Length % 2);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write(format);
        writer.Write((ushort)1);
        writer.Write(24000);
        writer.Write(24000 * width / 8);
        writer.Write((ushort)(width / 8));
        writer.Write(width);
        writer.Write("data"u8);
        writer.Write(samples.Length);
        writer.Write(samples);
        if ((samples.Length & 1) != 0) writer.Write((byte)0);
        return stream.ToArray();
    }

    // The original mixer loop, one voice at a time. Its samples are the contract for the optimized one.
    private sealed class ReferenceVoice(SoundClip clip, float gain, float pan, float pitch, bool loop, AudioBus bus, int rate)
    {
        private double _position;
        private readonly double _step = (double)clip.SampleRate / rate * pitch;
        private float _left = gain * (1 - MathF.Max(pan, 0)), _right = gain * (1 + MathF.Min(pan, 0));
        private float _targetLeft, _targetRight;
        private int _ramp;
        public bool Ended;

        public void SetMix(float gain, float pan)
        {
            _targetLeft = gain * (1 - MathF.Max(0, pan));
            _targetRight = gain * (1 + MathF.Min(0, pan));
            _ramp = rate / 50;
        }

        public void Mix(Span<float> output, float master, float music, float effects)
        {
            var samples = clip.Samples;
            int channels = clip.Channels, frames = clip.Frames;
            float gain = master * (bus == AudioBus.Music ? music : effects);
            for (int i = 0; i < output.Length && !Ended; i += 2)
            {
                if (_ramp > 0)
                {
                    _left += (_targetLeft - _left) / _ramp;
                    _right += (_targetRight - _right) / _ramp;
                    --_ramp;
                }
                int frame = (int)_position;
                int next = frame + 1 == frames ? loop ? 0 : frame : frame + 1;
                int a = frame * channels, b = next * channels, r = channels - 1;
                float t = (float)(_position - frame);
                output[i] += (samples[a] * (1 - t) + samples[b] * t) * (gain * _left);
                output[i + 1] += (samples[a + r] * (1 - t) + samples[b + r] * t) * (gain * _right);
                _position += _step;
                if (_position < frames) continue;
                if (loop) _position %= frames;
                else Ended = true;
            }
        }
    }

    private static void CompareMixerWithReference()
    {
        var random = new Random(77);
        var clips = new List<SoundClip>();
        foreach (var (rate, channels, frames) in new[] { (48000, 1, 1), (48000, 2, 1), (44100, 1, 700), (22050, 2, 333), (24000, 1, 5000), (96000, 2, 4001) })
        {
            var samples = new float[frames * channels];
            for (int i = 0; i < samples.Length; i++) samples[i] = random.NextSingle() * 2 - 1;
            clips.Add(new(rate, channels, samples));
        }
        var mixer = new AudioMixer(capacity: 8) { MasterGain = .9f, MusicGain = .37f, EffectsGain = .81f };
        var slots = new (VoiceHandle Handle, ReferenceVoice Voice)?[8];
        bool same = true, count = true;
        int ended = 0, ramps = 0;
        for (int block = 0; block < 600; block++)
        {
            // Voices are summed in slot order, so fill the first free slot exactly as Play does.
            int free = Array.FindIndex(slots, s => s == null);
            if (free >= 0 && block % 3 == 0)
            {
                var clip = clips[random.Next(clips.Count)];
                float gain = random.NextSingle(), pan = random.NextSingle() * 2 - 1, pitch = .01f + random.NextSingle() * 3;
                bool loop = random.Next(2) == 0;
                var bus = (AudioBus)random.Next(2);
                slots[free] = (mixer.Play(clip, gain, pan, pitch, loop, bus), new(clip, gain, pan, pitch, loop, bus, mixer.SampleRate));
            }
            int index = random.Next(slots.Length);
            if (slots[index] is { } changed)
            {
                if (random.Next(20) == 0)
                {
                    same &= mixer.Stop(changed.Handle);
                    slots[index] = null;
                }
                else if (random.Next(4) == 0)
                {
                    float gain = random.NextSingle(), pan = random.NextSingle() * 2 - 1;
                    same &= mixer.SetMix(changed.Handle, gain, pan);
                    changed.Voice.SetMix(gain, pan);
                    ramps++;
                }
            }
            // Ramps last 960 frames. Block sizes below, at and above that end them at a border and in the middle.
            var actual = new float[2 * new[] { 0, 1, 100, 480, 480, 960, 1500 }[random.Next(7)]];
            var expected = new float[actual.Length];
            Array.Fill(actual, 3);
            mixer.Mix(actual);
            for (int i = 0; i < slots.Length; i++)
            {
                if (slots[i] is not { } slot) continue;
                slot.Voice.Mix(expected, .9f, .37f, .81f);
                if (!slot.Voice.Ended) continue;
                slots[i] = null;
                ended++;
            }
            for (int i = 0; i < expected.Length; i++) expected[i] = Math.Clamp(expected[i], -1, 1);
            same &= System.Runtime.InteropServices.MemoryMarshal.AsBytes<float>(actual)
                .SequenceEqual(System.Runtime.InteropServices.MemoryMarshal.AsBytes<float>(expected));
            count &= mixer.PlayingCount == slots.Count(s => s != null);
        }
        Check(same && count && ended > 10 && ramps > 10,
            "Mixed samples match the per-frame reference bit for bit with loops, one-shots, pitch and ramps");
        mixer.StopAll();
        float[] idle = [1, -1];
        mixer.Mix(idle);
        Check(idle is [0, 0], "Silence replaces old samples when no voice plays");
    }

    private static void AudioDeviceTests()
    {
        foreach (int rate in new[] { 48000, 16000, 48000 })
        {
            using var device = new GameAudioDevice(new AudioMixer(rate));
            // Require multiple callbacks after the four startup buffers.
            SpinWait.SpinUntil(() => device.SubmittedFrames >= rate / 5 || device.Fault != null, 5000);
            if (device.Fault is { } error) throw error;
            Check(device.Running && device.SubmittedFrames >= rate / 5,
                $"Audio {rate} Hz accepted {device.SubmittedFrames} silent frames");
            device.Dispose();
            if (device.Fault is { } closeError) throw closeError;
            long stopped = device.SubmittedFrames;
            Thread.Sleep(30);
            Check(!device.Running && device.SubmittedFrames == stopped, "Stopped output and joined the mixer thread");
        }
    }

    private static void AudioTests(string folder, bool output)
    {
        var wave = Wave(1, 16, [0, 0, 0, 64, 0, 128]);
        var clip = SoundClip.DecodeWave(wave);
        Check(clip is { SampleRate: 24000, Channels: 1, Frames: 3 }
            && clip.Samples.SequenceEqual([0f, .5f, -1]), "Decode PCM16 WAV with negative values");
        Check(SoundClip.DecodeWave(Wave(1, 8, [128])).Samples[0] == 0 &&
              SoundClip.DecodeWave(Wave(1, 24, [0, 0, 192])).Samples[0] == -.5f &&
              SoundClip.DecodeWave(Wave(1, 32, [0, 0, 0, 64])).Samples[0] == .5f &&
              SoundClip.DecodeWave(Wave(3, 32, [0, 0, 128, 63])).Samples[0] == 1,
              "Decode padded 8/24-bit, signed 32-bit and IEEE float WAV");
        Throws<InvalidDataException>(() => SoundClip.DecodeWave(wave.AsSpan(0, wave.Length - 1)), "Reject truncated WAV");
        Throws<InvalidDataException>(() => SoundClip.DecodeWave(Wave(1, 16, [0])), "Reject incomplete PCM frames");
        Throws<InvalidDataException>(() => SoundClip.DecodeWave(Wave(3, 32, [0, 0, 192, 127])), "Reject non-finite WAV");
        Throws<InvalidDataException>(() => SoundClip.DecodeWave(Wave(7, 8, [0, 0])), "Reject unsupported audio codecs");

        // Two 20 ms Opus silence packets, 312 frames of pre-skip and a trimmed final packet.
        byte[] opus = Convert.FromBase64String("T2dnUwACAAAAAAAAAAAHAAAAAAAAAIELNS8BE09wdXNIZWFkAQE4AYC7AAAAAABPZ2dTAAAAAAAAAAAAAAcAAAABAAAAGMARqAEQT3B1c1RhZ3MAAAAAAAAAAE9nZ1MABPgEAAAAAAAABwAAAAIAAADhU+qAAgMD+P/++P/+");
        var song = OpusTrack.Read(opus);
        Check(song is { Channels: 1, Frames: 960, PreSkip: 312, Packets.Count: 2 } && song.Duration == .02,
            "Read mono Opus with gapless playback bounds");
        Throws<InvalidDataException>(() => OpusTrack.Read(opus.AsMemory(0, opus.Length - 1)), "Reject truncated Opus");
        Throws<InvalidDataException>(() => OpusTrack.Read(opus.Concat(opus).ToArray()), "Reject chained music");
        opus[^1] ^= 1;
        Throws<InvalidDataException>(() => OpusTrack.Read(opus), "Verify Ogg page CRC");

        var mixer = new AudioMixer(capacity: 2);
        var handle = mixer.Play(clip, pan: -1);
        float[] block = new float[12];
        mixer.Mix(block);
        Check(block.AsSpan().SequenceEqual([0f,0,.25f,0,.5f,0,-.25f,0,-1,0,-1,0])
            && !mixer.Stop(handle) && mixer.PlayingCount == 0, "Stereo panning, resampling and voice reclamation");
        var stereo = new SoundClip(48000, 2, [.5f, -.5f, 1f, 1f]);
        mixer.MusicGain = .25f;
        mixer.EffectsGain = .5f;
        var music = mixer.Play(stereo, pitch: 2, loop: true, bus: AudioBus.Music);
        var effect = mixer.Play(stereo, loop: true);
        Check(mixer.Play(clip) == default && mixer.PlayingCount == 2, "Bound voice capacity");
        mixer.Mix(block.AsSpan(0, 2));
        Check(block[0] == .375f && block[1] == -.375f, "Mix stereo music and effects with independent gain");
        mixer.Paused = true;
        mixer.Mix(block);
        Check(block.All(v => v == 0), "Paused mixer clears the output");
        mixer.Paused = false;
        mixer.Mix(block);
        Check(block[0] == .625f && block[1] == .375f && block[3] == -.375f,
            "Resume at the held frame and wrap at double pitch");
        Check(mixer.Stop(effect) && !mixer.Stop(effect) && mixer.Stop(music), "Stop only matching voice handles");
        mixer.EffectsGain = 1;
        mixer.Play(stereo, loop: true);
        mixer.Play(stereo, loop: true);
        mixer.Mix(block);
        Check(block[2] == 1 && block[3] == 1, "Clamp summed PCM output");
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++) mixer.Mix(block);
        Check(GC.GetAllocatedBytesForCurrentThread() == before, "No managed allocations in steady state mixer");
        mixer.StopAll();

        var steady = new SoundClip(24000, 1, [1f, 1f]);
        var moving = mixer.Play(steady, .25f, -1, loop: true);
        Check(mixer.SetMix(moving, .5f, 1) && !mixer.SetMix(handle, .8f), "Move only a live loop");
        var ramp = new float[2 * (mixer.SampleRate / 50 + 1)];
        mixer.Mix(ramp);
        Check(ramp[0] > .24f && ramp[1] is > 0 and < .01f && ramp[^2] == 0 && ramp[^1] == .5f &&
            mixer.Stop(moving) && !mixer.SetMix(moving, 1), "Ramp across both channels without restarting");
        Throws<ArgumentOutOfRangeException>(() => mixer.SetMix(default, float.NaN), "Reject invalid mix targets");

        CompareMixerWithReference();

        string wav = Path.Combine(folder, "pickup.wav"), ppm = Path.Combine(folder, "flag.ppm");
        try
        {
            File.WriteAllBytes(wav, wave);
            File.WriteAllText(ppm, "P3\n2 1\n255\n192 99 55 10 255 127\n");
            using var store = new SoundStore(mixer);
            var live = store.Load(wav);
            mixer.Play(live, loop: true);
            Check(ReferenceEquals(live, store.Load(wav)) && store.Count == 1 && store.Unload(wav)
                && mixer.PlayingCount == 0 && store.Count == 0, "Cache WAV and release live voices on unload");
            Draw(Context(), ui =>
            {
                if (!ui.IsPresentationPass) return;
                using var images = new TextureStore(ui);
                var image = images.Load(ppm);
                Check(ReferenceEquals(image, images.Load(ppm)) && image.Width == 2 && image.Height == 1
                    && images.ResidentPixelBytes == 8 && images.Unload(ppm) && images.ResidentPixelBytes == 0,
                    "Load, cache and release a texture from disk");
            });
            using var sound = new StudioSound(false);
            var doc = StudioScenes.New("Grove");
            using var game = StudioGame.Create(doc with { Entities = doc.Entities.SetItem(3, doc.Entities[3] with { Sound = "pickup.wav" }) });
            sound.Start(game, folder);
            game.Sound!("pickup.wav", 1);
            Check(sound.Mixer.PlayingCount == 2, "Scene sound and synthesized backing track start together");
            var track = new float[8192];
            sound.Mixer.Mix(track);
            Check(track.Any(v => v != 0) && sound.Mixer.PlayingCount == 1, "Music continues after the effect");
            sound.Stop();
            Check(sound.Mixer.PlayingCount == 0, "Stop releases studio voices");
        }
        finally { File.Delete(wav); File.Delete(ppm); }

        if (!output) return;
        mixer.MasterGain = 0;
        mixer.Play(clip, loop: true);
        using var device = new GameAudioDevice(mixer);
        SpinWait.SpinUntil(() => device.SubmittedFrames >= 4800 || device.Fault != null, 5000);
        if (device.Fault is { } error) throw error;
        Check(device.Running && device.SubmittedFrames >= 4800,
            $"Native audio accepted {device.SubmittedFrames} silent frames");
    }
}
