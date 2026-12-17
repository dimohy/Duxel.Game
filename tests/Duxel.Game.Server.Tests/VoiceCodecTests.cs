using Duxel.Game;
using System.Text;

internal static class VoiceCodecTests
{
    internal static void Verify()
    {
        var settings = GameVoiceSettings.Parse("""{"command":123,"fullVolume":8,"range":20}"""u8.ToArray());
        if (settings != new GameVoiceSettings(123, 8, 20)) throw new Exception("Voice settings mismatch.");
        foreach (var bad in new[] { "{}", "[]", "{", """{"command":0,"range":20,"fullVolume":10}""",
            """{"command":1,"range":12,"fullVolume":12}""", """{"command":1,"range":1e999,"fullVolume":1}""",
            """{"command":255,"range":33,"fullVolume":1,"autoStart":true}""" })
        {
            try { GameVoiceSettings.Parse(Encoding.UTF8.GetBytes(bad)); throw new Exception("Accepted " + bad); }
            catch (InvalidDataException) { }
        }
        using var device = GameAudioDevice.CreateVoiceDevice();
        if (device.Microphone != MicrophoneState.Off) throw new Exception("Voice cannot start unmuted.");
        var options = device.GetMicrophonesAsync().GetAwaiter().GetResult();
        if (options.Devices.Select(d=>d.Id).Distinct().Count()!=options.Devices.Length ||
            options.Devices.Any(d=>string.IsNullOrWhiteSpace(d.Id)) || device.Microphone != MicrophoneState.Off)
            throw new Exception("Enumerating inputs must be passive and unambiguous.");
        // Impossible identifier. No capture device should be opened.
        device.StartMicrophone("absent-input");
        if (!SpinWait.SpinUntil(()=>device.Microphone == MicrophoneState.Unavailable,TimeSpan.FromSeconds(2)))
            throw new Exception("An absent microphone must not fall back to the default.");
        device.SetMicrophone(false);
        using var codec = new StudioVoiceCodec();
        var samples = new short[GameVoiceChat.FrameSamples];
        var packet = new byte[200];
        var decoded = new short[samples.Length];
        int bytes = 0;
        double energy = 0;
        for (uint i = 0; i < 25; i++)
        {
            for (int j = 0; j < samples.Length; j++)
                samples[j] = (short)(9500 * Math.Sin(2 * Math.PI * 450 * j / GameVoiceChat.SampleRate));
            int n = codec.Encode(samples, packet);
            if (n is < 1 or > 200 || !codec.Decode(1, i + 1, packet.AsSpan(0, n), decoded))
                throw new Exception("Invalid speech packet.");
            bytes += n;
            foreach (var sample in decoded) energy += sample * sample;
        }
        double rms = Math.Sqrt(energy / GameVoiceChat.SampleRate);
        if (rms < 1000 || bytes > 4000) throw new Exception("Poor voice level or bandwidth.");
        codec.ResetEncoder();
        var rng = new Random(432);
        for (uint i = 0; i < 300; i++)
        {
            rng.NextBytes(packet);
            codec.Decode((int)(i % 54), i, packet.AsSpan(0, rng.Next(1, packet.Length)), decoded);
        }
        Console.WriteLine($"PASS voice settings, opt-in, 1s managed Opus ({bytes} bytes, RMS {rms:0}), bounded decoders and malformed packets");
    }
}
