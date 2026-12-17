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
