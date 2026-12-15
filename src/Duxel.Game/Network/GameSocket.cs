#if NET9_0_OR_GREATER
using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;

namespace Duxel.Game;

/// <summary>One browser socket per player. A single read loop dispatches independent replies by ID.</summary>
internal sealed class GameSocket : IAsyncDisposable
{
    private readonly ClientWebSocket _socket;
    private readonly SemaphoreSlim _writer = new(1, 1);
    private readonly SemaphoreSlim _slots = new(GameWire.MaxStreams, GameWire.MaxStreams);
    private readonly ConcurrentDictionary<uint, TaskCompletionSource<byte[]>> _calls = new();
    private readonly CancellationTokenSource _closing = new();
    private readonly Task _reader;
    private uint _sequence;
    private int _disposed;

    private GameSocket(ClientWebSocket socket)
    {
        _socket = socket;
        _reader = ReadReplies();
    }

    internal static async Task<GameSocket> ConnectAsync(Uri uri, string instance, GameProfile profile,
        ushort version, CancellationToken ct)
    {
        if (!uri.IsAbsoluteUri || (uri.Scheme != "wss" && !(uri.IsLoopback && uri.Scheme == "ws")) ||
            uri.UserInfo.Length != 0 || uri.Fragment.Length != 0)
            throw new ArgumentException("Use wss://, or ws:// for a loopback test.", nameof(uri));
        var socket = new ClientWebSocket();
        try
        {
            socket.Options.AddSubProtocol(SocketWire.Protocol);
            if (!OperatingSystem.IsBrowser())
            {
                var page = new UriBuilder(uri) { Scheme = uri.Scheme == "wss" ? "https" : "http" };
                socket.Options.SetRequestHeader("Origin", page.Uri.GetLeftPart(UriPartial.Authority));
            }
            await socket.ConnectAsync(uri, ct);
            if (socket.SubProtocol != SocketWire.Protocol) throw new InvalidDataException("Missing game subprotocol.");
            var game = new GameSocket(socket);
            var hello = profile.Hello(instance, version);
            try { await game.CallAsync(0, hello, ct); return game; }
            catch { await game.DisposeAsync(); throw; }
            finally { CryptographicOperations.ZeroMemory(hello); }
        }
        catch (WebSocketException error) { socket.Dispose(); throw new IOException("Game connection failed.", error); }
        catch { socket.Dispose(); throw; }
    }

    internal async ValueTask<byte[]> CallAsync(byte code, ReadOnlyMemory<byte> body, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        await _slots.WaitAsync(ct);
        uint id = 0;
        var completion = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            await _writer.WaitAsync(ct);
            try
            {
                do { id = unchecked(++_sequence); } while (id == 0 || !_calls.TryAdd(id, completion));
                if (Volatile.Read(ref _disposed) != 0 || _closing.IsCancellationRequested)
                    throw new IOException("Game connection closed.");
                await SocketWire.SendAsync(_socket, id, code, body, ct);
            }
            catch (WebSocketException error) { throw new IOException("Game message failed.", error); }
            finally { _writer.Release(); }
        }
        catch
        {
            if (id == 0 || _calls.TryRemove(id, out _)) _slots.Release();
            throw;
        }
        // The caller can leave immediately. The request still occupies a server slot
        // until its reply arrives or the reader terminates.
        using var cancellation = ct.Register(() => completion.TrySetCanceled(ct));
        return await completion.Task;
    }

    private async Task ReadReplies()
    {
        Exception failure = new EndOfStreamException();
        try
        {
            while (!_closing.IsCancellationRequested)
            {
                var (id, status, body) = await SocketWire.ReadAsync(_socket, GameWire.MaxReply, _closing.Token);
                if (!_calls.TryRemove(id, out var completion)) continue;
                _slots.Release();
                if (status == 0) completion.TrySetResult(body);
                else completion.TrySetException(new GameRequestException(Encoding.UTF8.GetString(body)));
            }
        }
        catch (Exception e) when (e is IOException or WebSocketException or InvalidDataException or
            OperationCanceledException or ObjectDisposedException)
        {
            failure = new IOException("Game socket closed.", e);
        }
        finally
        {
            _closing.Cancel();
            foreach (var id in _calls.Keys)
                if (_calls.TryRemove(id, out var call))
                {
                    _slots.Release();
                    call.TrySetException(failure);
                }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try
        {
            // An aborted ReceiveAsync aborts the whole socket. Send the close frame first,
            // while a navigating browser can still notify its peer.
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await _writer.WaitAsync(timeout.Token);
            try
            {
                if (_socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
                    await _socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", timeout.Token);
            }
            finally { _writer.Release(); }
            await _reader.WaitAsync(timeout.Token);
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException or IOException)
        {
            // The peer or browser may have already closed during navigation.
        }
        finally
        {
            _closing.Cancel();
            _socket.Dispose();
            await _reader;
            _closing.Dispose();
        }
    }
}
#endif
