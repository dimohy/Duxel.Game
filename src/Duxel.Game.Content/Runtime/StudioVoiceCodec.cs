#if DUXEL_VOICE
using Concentus;
using Concentus.Enums;
using Concentus.Structs;

namespace Duxel.Game;

/// <summary>Managed Opus, mono 16 kHz. No runtime search for native codec DLLs on either AOT target.</summary>
internal sealed class StudioVoiceCodec : IGameVoiceCodec
{
    private sealed record Source(IOpusDecoder Decoder)
    {
        internal uint Sequence;
        internal long Last;
    }

    private readonly Dictionary<int, Source> _speakers = [];
    private IOpusEncoder? _encoder;

    // The factory can load native libraries and its opt-out is process-wide. Bind
    // the managed implementation explicitly without touching another game's policy.
#pragma warning disable CS0618
    private static IOpusEncoder Encoder() => new OpusEncoder(GameVoiceChat.SampleRate, 1, OpusApplication.OPUS_APPLICATION_VOIP)
    {
        Bitrate = 20000, Complexity = 4, SignalType = OpusSignal.OPUS_SIGNAL_VOICE, UseVBR = true
    };
    private static IOpusDecoder Decoder() => new OpusDecoder(GameVoiceChat.SampleRate, 1);
#pragma warning restore CS0618

    public int Encode(ReadOnlySpan<short> input, Span<byte> packet) =>
        (_encoder ??= Encoder()).Encode(input, GameVoiceChat.FrameSamples, packet, packet.Length);

    public void ResetEncoder() => _encoder?.ResetState();

    public bool Decode(int speaker, uint sequence, ReadOnlySpan<byte> packet, Span<short> output)
    {
        if (!_speakers.TryGetValue(speaker, out var source))
        {
            if (_speakers.Count >= 48)
            {
                var oldest = _speakers.MinBy(s => s.Value.Last);
                oldest.Value.Decoder.Dispose();
                _speakers.Remove(oldest.Key);
            }
            _speakers.Add(speaker, source = new(Decoder()));
        }
        long now = Environment.TickCount64;
        if (sequence != source.Sequence + 1 || now - source.Last > 1000) source.Decoder.ResetState();
        source.Sequence = sequence;
        source.Last = now;
        try
        {
            if (source.Decoder.Decode(packet, output, GameVoiceChat.FrameSamples, false) == output.Length) return true;
        }
        catch (Exception ex) when (ex is OpusException or ArgumentException or IndexOutOfRangeException or OverflowException)
        {
            // A malformed remote packet must not interrupt other speakers or the game.
        }
        source.Decoder.ResetState();
        return false;
    }

    public void Dispose()
    {
        _encoder?.Dispose();
        foreach (var speaker in _speakers.Values) speaker.Decoder.Dispose();
        _speakers.Clear();
    }
}
#endif
