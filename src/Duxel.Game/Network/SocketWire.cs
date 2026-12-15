#if NET9_0_OR_GREATER
using System.Buffers;
using System.Buffers.Binary;
using System.Net.WebSockets;

namespace Duxel.Game;

// A WebSocket message contains the request ID and the same command/length/body as GameWire.
// One reader and one serialized writer per connection. A request and its reply share an ID.
internal static class SocketWire
{
    public const string Protocol = "duxel-game.v1";
    private const int HeaderSize = 9;

    public static async ValueTask SendAsync(WebSocket socket, uint id, byte code, ReadOnlyMemory<byte> body,
        CancellationToken ct)
    {
        var storage = ArrayPool<byte>.Shared.Rent(HeaderSize + body.Length);
        try
        {
            var frame = storage.AsMemory(0, HeaderSize + body.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(frame.Span, id);
            frame.Span[4] = code;
            BinaryPrimitives.WriteInt32LittleEndian(frame.Span[5..], body.Length);
            body.CopyTo(frame[HeaderSize..]);
            await socket.SendAsync(frame, WebSocketMessageType.Binary, true, ct);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(storage, clearArray: true);
        }
    }

    public static async ValueTask<(uint Id, byte Code, byte[] Body)> ReadAsync(WebSocket socket, int limit,
        CancellationToken ct)
    {
        var header = new byte[HeaderSize];
        bool final = await ReadExactlyAsync(socket, header, ct);
        uint id = BinaryPrimitives.ReadUInt32LittleEndian(header);
        int size = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(5));
        if (id == 0 || size < 0 || size > limit || final != (size == 0))
            throw new InvalidDataException("Invalid game message header.");
        var body = new byte[size];
        if (size > 0 && !await ReadExactlyAsync(socket, body, ct))
            throw new InvalidDataException("Trailing data in game message.");
        return (id, header[4], body);
    }

    private static async ValueTask<bool> ReadExactlyAsync(WebSocket socket, Memory<byte> remaining, CancellationToken ct)
    {
        while (true)
        {
            var part = await socket.ReceiveAsync(remaining, ct);
            if (part.MessageType == WebSocketMessageType.Close) throw new EndOfStreamException();
            if (part.MessageType != WebSocketMessageType.Binary || part.Count == 0)
                throw new InvalidDataException("Expected a binary game message.");
            remaining = remaining[part.Count..];
            if (remaining.IsEmpty) return part.EndOfMessage;
            if (part.EndOfMessage) throw new InvalidDataException("Incomplete game message.");
        }
    }
}
#endif
