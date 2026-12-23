using System.Net.WebSockets;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Duxel.Game.Server;

public sealed partial class GameHost
{
    private readonly SemaphoreSlim _webClients = new(512, 512);
    internal TimeSpan WebIdle { get; set; } = TimeSpan.FromSeconds(90);

    /// <summary>Opt in on the loopback service listener, behind a TLS reverse proxy.
    /// Pass the exact public page origin including any non-default port.</summary>
    public void MapWebPlayers(WebApplication app, Uri origin)
    {
        if (!origin.IsAbsoluteUri || origin.UserInfo.Length != 0 ||
            (origin.Scheme != "https" && !(origin.IsLoopback && origin.Scheme == "http")) ||
            origin.AbsolutePath != "/" || origin.Query.Length != 0 || origin.Fragment.Length != 0)
            throw new ArgumentException("Use an HTTPS origin, or HTTP on loopback.", nameof(origin));
        string allowed = origin.GetLeftPart(UriPartial.Authority);
        app.UseWebSockets();
        app.Map("/games/" + Instance.Id + "/socket", async (HttpContext http) =>
        {
            if (!string.Equals(http.Request.Headers.Origin, allowed, StringComparison.OrdinalIgnoreCase))
            {
                http.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
            if (!http.WebSockets.IsWebSocketRequest ||
                !http.WebSockets.WebSocketRequestedProtocols.Contains(SocketWire.Protocol, StringComparer.Ordinal))
            {
                http.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }
            if (!_webClients.Wait(0))
            {
                http.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                return;
            }
            try
            {
                using var socket = await http.WebSockets.AcceptWebSocketAsync(SocketWire.Protocol);
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(
                    http.RequestAborted, app.Lifetime.ApplicationStopping);
                await ServeWebAsync(socket, stop);
            }
            catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or IOException or InvalidDataException)
            {
                // Disconnections, timeouts and malformed frames end only this player session.
                http.Abort();
            }
            finally { _webClients.Release(); }
        });
    }

    private async Task ServeWebAsync(WebSocket socket, CancellationTokenSource stop)
    {
        var ct = stop.Token;
        using var hello = CancellationTokenSource.CreateLinkedTokenSource(ct);
        hello.CancelAfter(TimeSpan.FromSeconds(8));
        var first = await SocketWire.ReadAsync(socket, 75, hello.Token);
        var player = Identify(first.Code, first.Body, out var reason);
        if (player == null)
        {
            await SocketWire.SendAsync(socket, first.Id, 1, Encoding.UTF8.GetBytes(reason), hello.Token);
            await socket.CloseOutputAsync(WebSocketCloseStatus.PolicyViolation, reason, hello.Token);
            return;
        }

        var handlers = new Dictionary<uint, Task>();
        using var writer = new SemaphoreSlim(1, 1);
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
        try
        {
            await SocketWire.SendAsync(socket, first.Id, 0, ReadOnlyMemory<byte>.Empty, hello.Token);
            while (!ct.IsCancellationRequested)
            {
                // A reply can be visible at the peer just before its sender task completes.
                // Apply back pressure here instead of disconnecting a full but healthy client.
                if (handlers.Count >= GameWire.MaxStreams) await Task.WhenAny(handlers.Values);
                idle.CancelAfter(WebIdle);
                var (id, code, body) = await SocketWire.ReadAsync(socket, GameWire.MaxRequest, idle.Token);
                // Waiting for a handler above does not count as a silent client.
                idle.CancelAfter(Timeout.InfiniteTimeSpan);
                foreach (var entry in handlers)
                    if (entry.Value.IsCompleted)
                    {
                        await entry.Value;
                        handlers.Remove(entry.Key);
                    }
                if (code == 0 || handlers.ContainsKey(id))
                    throw new InvalidDataException("Invalid game request sequence.");
                handlers.Add(id, ReplyAsync(id, code, body));
            }
        }
        catch (EndOfStreamException) when (socket.State == WebSocketState.CloseReceived)
        {
            // Finish pending writers before replying to the close frame.
        }
        finally
        {
            stop.Cancel();
            try { await Task.WhenAll(handlers.Values); }
            finally { _game.Disconnected(player); }
        }
        if (socket.State == WebSocketState.CloseReceived)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", timeout.Token);
        }

        async Task ReplyAsync(uint id, byte code, byte[] body)
        {
            // A long map operation must not prevent receiving a movement update.
            await Task.Yield();
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(15));
            try
            {
                var (status, result) = await DispatchAsync(_game, player, code, body, deadline.Token);
                await writer.WaitAsync(deadline.Token);
                try { await SocketWire.SendAsync(socket, id, status, result, deadline.Token); }
                finally { writer.Release(); }
            }
            catch (Exception ex) when (ex is OperationCanceledException or WebSocketException or IOException)
            {
                stop.Cancel();
            }
        }
    }
}
