using System.Buffers.Binary;
using System.Net.Security;
using System.Text;

namespace Duxel.Game;

internal static class GameWire
{
    public static readonly SslApplicationProtocol Alpn = new("duxel-game/1");
    public const int MaxRequest = 512 * 1024, MaxReply = 4 * 1024 * 1024;
    public const int MaxStreams = 16;
    private const int MaxCombined = 16 * 1024;

    // One typed command per bidirectional stream. Lengths are little-endian and bounded before allocation.
    // Small messages go out in one write. The buffer is not pooled, because a canceled QUIC send may still read it.
    // Pass secret to keep the only copy of the body in the buffer that the caller erases.
    public static async ValueTask WriteAsync(Stream stream, byte code, ReadOnlyMemory<byte> body, CancellationToken ct,
        bool secret = false)
    {
        bool combined = !secret && body.Length <= MaxCombined;
        byte[] message = new byte[combined ? 5 + body.Length : 5];
        message[0] = code;
        BinaryPrimitives.WriteInt32LittleEndian(message.AsSpan(1), body.Length);
        if (combined) body.Span.CopyTo(message.AsSpan(5));
        await stream.WriteAsync(message, ct);
        if (!combined && !body.IsEmpty) await stream.WriteAsync(body, ct);
    }

    public static async ValueTask<(byte Code, byte[] Body)> ReadAsync(Stream stream, int limit, CancellationToken ct)
    {
        byte[] header = new byte[5];
        await stream.ReadExactlyAsync(header, ct);
        int length = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(1));
        if (length < 0 || length > limit) throw new InvalidDataException("Game packet exceeds limit.");
        byte[] payload = new byte[length];
        await stream.ReadExactlyAsync(payload, ct);
        return (header[0], payload);
    }
}
