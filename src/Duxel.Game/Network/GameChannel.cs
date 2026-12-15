#if NET9_0_OR_GREATER
using System.Text;

namespace Duxel.Game;

/// <summary>One ordered lane for a repeating command. Dispose if either end loses framing.</summary>
public sealed class GameChannel : IAsyncDisposable
{
    private readonly Stream? _stream;
    private readonly GameSocket? _socket;
    private readonly byte _code;
    private int _pending;
    private bool _faulted;

    internal GameChannel(Stream stream, byte command) => (_stream, _code) = (stream, command);
    internal GameChannel(GameSocket socket, byte command) => (_socket, _code) = (socket, command);

    public async ValueTask<byte[]> ExchangeAsync(ReadOnlyMemory<byte> body, CancellationToken ct = default)
    {
        if (body.Length > GameWire.MaxRequest) throw new ArgumentOutOfRangeException(nameof(body));
        if (Interlocked.CompareExchange(ref _pending, 1, 0) != 0)
            throw new InvalidOperationException("Wait for the previous channel response before sending again.");
        try
        {
            if (_faulted) throw new IOException("Reopen the interrupted game channel.");
            if (_socket != null) return await _socket.CallAsync(_code, body, ct);
            await GameWire.WriteAsync(_stream!, _code, body, ct);
            var (status, reply) = await GameWire.ReadAsync(_stream!, GameWire.MaxReply, ct);
            if (status != 0) throw new GameRequestException(Encoding.UTF8.GetString(reply));
            return reply;
        }
        catch (GameRequestException) { throw; }
        catch { _faulted = true; throw; }
        finally { Volatile.Write(ref _pending, 0); }
    }

    public ValueTask DisposeAsync()
    {
        _faulted = true;
        return _stream?.DisposeAsync() ?? default;
    }
}
#endif
