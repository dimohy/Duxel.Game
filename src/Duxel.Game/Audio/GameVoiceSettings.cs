using System.Text.Json;

namespace Duxel.Game;

/// <summary>Opt in by adding this asset to a Studio project. Share it with the server game.</summary>
public sealed record GameVoiceSettings(byte Command, double FullVolume, double Range)
{
    public const string Asset = "Assets/voice.json";

    public static GameVoiceSettings Parse(ReadOnlyMemory<byte> data)
    {
        if (data.Span.StartsWith("\uFEFF"u8)) data = data[3..];
        if (data.Length > 1024) throw new InvalidDataException("voice.json must be at most 1 KiB.");
        try
        {
            using var doc = JsonDocument.Parse(data);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object && root.EnumerateObject().Count() == 3 &&
                root.TryGetProperty("command", out var op) && op.ValueKind == JsonValueKind.Number &&
                op.TryGetByte(out byte command) && command != 0 &&
                root.TryGetProperty("fullVolume", out var full) && full.ValueKind == JsonValueKind.Number &&
                full.TryGetDouble(out double near) && near >= 0 &&
                root.TryGetProperty("range", out var limit) && limit.ValueKind == JsonValueKind.Number &&
                limit.TryGetDouble(out double range) && double.IsFinite(range) && near < range)
                return new(command, near, range);
        }
        catch (JsonException error) { throw new InvalidDataException("Invalid voice.json.", error); }
        throw new InvalidDataException("voice.json requires command (1–255), fullVolume and range (0 <= fullVolume < range).");
    }
}

public enum MicrophoneState { Off, Requesting, On, Denied, Unavailable, Interrupted }

/// <summary>Opaque, local input identifier. Never include it in a game packet or log.</summary>
public sealed record GameMicrophone(string Id, string Label);

/// <summary>Selectable inputs in addition to the system default (empty ID).
/// Enumeration is an explicit user action and never enables transmission.</summary>
public sealed record GameMicrophoneList(GameMicrophone[] Devices, MicrophoneState? Error = null);

/// <summary>Game-thread audio bridge. Capture and play 40 ms of mono signed PCM at 16 kHz.
/// Starting playback must never request a microphone. Stop must release a pending request too.</summary>
public interface IGameVoiceDevice : IDisposable
{
    MicrophoneState Microphone { get; }
    Task<GameMicrophoneList> GetMicrophonesAsync() => Task.FromResult(new GameMicrophoneList([]));
    void StartMicrophone(string deviceId)
    {
        if (!string.IsNullOrEmpty(deviceId)) throw new NotSupportedException("Device selection unavailable");
        SetMicrophone(true);
    }
    void SetMicrophone(bool enabled);
    bool Read(short[] samples);
    void Play(int speaker, short[] samples);
}

/// <summary>An Opus codec keeps one local encoder and independent per-speaker decoders.</summary>
public interface IGameVoiceCodec : IDisposable
{
    int Encode(ReadOnlySpan<short> input, Span<byte> packet);
    bool Decode(int speaker, uint sequence, ReadOnlySpan<byte> packet, Span<short> output);
    void ResetEncoder();
}
