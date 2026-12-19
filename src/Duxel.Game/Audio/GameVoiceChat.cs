using System.Buffers.Binary;

namespace Duxel.Game;

/// <summary>A proximity voice session on an existing game connection. Construct after
/// the server accepts the first pose. Pump on the game thread, including during chat.</summary>
public sealed partial class GameVoiceChat : IDisposable, IAsyncDisposable
{
    public const int SampleRate = VoiceWire.Rate, FrameSamples = VoiceWire.Samples;
    private readonly GameVoiceLink _link;
    private readonly IGameVoiceDevice _audio;
    private readonly IGameVoiceCodec _codec;
    private readonly short[] _frame = new short[FrameSamples];
    private readonly byte[] _encoded = new byte[VoiceWire.PacketLimit];
    private int _tail;
    private long _speaking, _hearing;
    private Task? _closed;
    private bool _requested;
    public Exception? Fault => _link.Fault;
    public long SentFrames { get; private set; }
    public long ReceivedFrames { get; private set; }
    public long InvalidFrames { get; private set; }
    public bool Speaking => Microphone == MicrophoneState.On && Environment.TickCount64 < _speaking;
    public bool Hearing => _closed == null && Environment.TickCount64 < _hearing;
    public MicrophoneState Microphone => _closed != null ? MicrophoneState.Off : _audio.Microphone;

    public GameVoiceChat(GameConnection connection, byte command, IGameVoiceDevice device, IGameVoiceCodec codec)
    {
        ArgumentNullException.ThrowIfNull(connection);
        _audio = device ?? throw new ArgumentNullException(nameof(device));
        _codec = codec ?? throw new ArgumentNullException(nameof(codec));
        _link = new(connection, command);
    }

    /// <summary>Call only from an explicit selection gesture. The browser
    /// may ask for permission in order to return labels.</summary>
    public Task<GameMicrophoneList> GetMicrophonesAsync()
    {
        ObjectDisposedException.ThrowIf(_closed != null, this);
        return _audio.GetMicrophonesAsync();
    }

    public void SetMicrophone(bool enabled) => SetMicrophone(enabled, "");

    /// <summary>Start on the selected input, or the current system default
    /// for an empty id. Mute before changing a running device.</summary>
    public void SetMicrophone(bool enabled, string deviceId)
    {
        ObjectDisposedException.ThrowIf(_closed != null, this);
        if (enabled && Fault != null) throw new InvalidOperationException("Voice connection unavailable.", Fault);
        if (enabled && Microphone is MicrophoneState.Requesting or MicrophoneState.On) return;
        if (enabled)
        {
            if (_requested) Reset();
            _deviceId = deviceId;
            SpeechError = null;
            _audio.StartMicrophone(deviceId);
        }
        else _audio.SetMicrophone(false);
        _requested = enabled;
        if (!enabled) Reset();
    }

    private void Reset()
    {
        StopSpeech();
        _requested = false;
        _tail = 0;
        _speaking = 0;
        _link.Mute();
        _codec.ResetEncoder();
        Array.Clear(_frame);
        Array.Clear(_encoded);
    }

    public void Pump()
    {
        if (_closed != null) return;
        if (Fault != null)
        {
            if (_requested) SetMicrophone(false);
            return;
        }
        if (_requested && Microphone is not (MicrophoneState.On or MicrophoneState.Requesting)) Reset();
        if (_requested && Microphone == MicrophoneState.On)
        {
            if (Mode != GameVoiceMode.Voice) PumpSpeech();
            for (int i = 0; _requested && i < VoiceWire.UploadLimit && _audio.Read(_frame); ++i)
            {
                // Hysteresis keeps word endings intact. Do not transmit a silent open mic.
                long power = 0;
                foreach (short value in _frame) power += value * value;
                // Fail closed. Text capture, including during loading and idle
                // recovery, cannot fall through to the voice codec or outbox.
                if (Mode != GameVoiceMode.Voice)
                {
                    if (_speech?.Capture(_frame, power) == true) _speaking = Environment.TickCount64 + 240;
                    continue;
                }
                if (power >= (long)FrameSamples * 120 * 120)
                {
                    _tail = 7;
                    _speaking = Environment.TickCount64 + 240;
                }
                else if (_tail > 0) _tail--;
                else continue;
                int length = _codec.Encode(_frame, _encoded);
                if (length <= 0) continue;
                _link.Submit(_encoded[..length]);
                SentFrames++;
            }
        }
        while (_link.Read() is { } bytes) Deliver(bytes);
    }

    private void Deliver(ReadOnlySpan<byte> input)
    {
        int count = 0;
        while (!input.IsEmpty)
        {
            if (input.Length < VoiceWire.Header || ++count > VoiceWire.ReplyLimit ||
                input[9] is 0 or > VoiceWire.PacketLimit || input.Length < VoiceWire.Header + input[9])
            { InvalidFrames++; return; }
            int speaker = BinaryPrimitives.ReadInt32LittleEndian(input);
            uint sequence = BinaryPrimitives.ReadUInt32LittleEndian(input[4..]);
            int level = input[8], length = input[9];
            var packet = input.Slice(VoiceWire.Header, length);
            input = input[(VoiceWire.Header + length)..];
            if (speaker <= 0 || level == 0 || !_codec.Decode(speaker, sequence, packet, _frame))
            { InvalidFrames++; continue; }
            if (level < 255)
                for (int i = 0; i < _frame.Length; ++i) _frame[i] = (short)(_frame[i] * level / 255);
            _audio.Play(speaker, _frame);
            _hearing = Environment.TickCount64 + 260;
            ReceivedFrames++;
        }
    }

    // Release the physical device synchronously even if the transport is still completing.
    public void Dispose()
    {
        if (_closed != null) return;
        StopSpeech();
        _closed = Task.WhenAll(_link.CloseAsync(), _speechClosed);
        Array.Clear(_frame);
        Array.Clear(_encoded);
        try { _audio.Dispose(); }
        finally { _codec.Dispose(); }
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return new(_closed!);
    }
}
