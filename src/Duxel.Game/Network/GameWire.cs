using System.Buffers.Binary;
using System.Net.Security;
using System.Text;

namespace Duxel.Game;

internal static class GameWire
{
    public static readonly SslApplicationProtocol Alpn = new("duxel-game/1");
    public const int MaxRequest = 512 * 1024, MaxReply = 4 * 1024 * 1024;
    public const int MaxStreams = 16;

    // One typed command per bidirectional stream. Lengths are little-endian and bounded before allocation.
    public static async ValueTask WriteAsync(Stream stream, byte code, ReadOnlyMemory<byte> body, CancellationToken ct)
    {
        byte[] header = new byte[5];
        header[0] = code;
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(1), body.Length);
        await stream.WriteAsync(header, ct);
        if (!body.IsEmpty) await stream.WriteAsync(body, ct);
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
