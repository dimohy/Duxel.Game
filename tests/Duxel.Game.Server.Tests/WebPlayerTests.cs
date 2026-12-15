using System.Net;
using System.Net.Sockets;
using Duxel.Game;
using Duxel.Game.Server;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

internal static class WebPlayerTests
{
    public static async Task Verify(GameHost stones, GameProfile profile, string directory, CancellationToken ct)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        var origin = new Uri($"http://127.0.0.1:{port}");
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls(origin.ToString());
        var traffic = new TrafficGame();
        using var other = new GameHost("echo", traffic, directory, new ServiceCollection(), create: true);
        await using var app = builder.Build();
        stones.MapWebPlayers(app, origin);
        other.MapWebPlayers(app, origin);
        await app.StartAsync(ct);
        Uri Socket(string id) => new($"ws://127.0.0.1:{port}/games/{id}/socket");
        try
        {
            using var client = new HttpClient { BaseAddress = origin };
            using var rejected = await client.GetAsync("/games/one/socket", ct);
            if (rejected.StatusCode != HttpStatusCode.Forbidden) throw new Exception("Origin required");
            foreach (var (id, version, reason) in new[] { ("two", 1, "unknown_game"), ("one", 2, "protocol_mismatch") })
            {
                try
                {
                    await using var wrong = await GameConnection.ConnectWebSocketAsync(Socket("one"), id, profile, (ushort)version, ct);
                    throw new Exception("Unexpected handshake");
                }
                catch (GameRequestException e) when (e.Message == reason) { }
            }
            await using (var web = await GameConnection.ConnectWebSocketAsync(Socket("one"), "one", profile, ct: ct))
            {
                if ((await web.RequestAsync(2, default, ct))[0] != 12) throw new Exception("Missing QUIC move");
                try { await web.RequestAsync(1, new byte[] { 1 }, ct); throw new Exception("Turn changed across transports"); }
                catch (GameRequestException e) when (e.Message == "not_your_turn") { }
            }
            Console.WriteLine("PASS web origin, handshake, shared QUIC and WebSocket state and player identity");
            await using var connection = await GameConnection.ConnectWebSocketAsync(Socket("echo"), "echo", profile, ct: ct);
            await using var channel = await connection.OpenChannelAsync(2, ct);
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var late = connection.RequestAsync(1, default, cancel.Token).AsTask();
            await traffic.Started.Task.WaitAsync(ct);
            cancel.Cancel();
            try { await late; throw new Exception("Expected cancellation"); }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
            var download = connection.RequestAsync(1, default, ct).AsTask();
            if ((await channel.ExchangeAsync(new byte[] { 7 }, ct))[0] != 7 || download.IsCompleted)
                throw new Exception("Movement blocked on web");
            traffic.Continue.TrySetResult();
            var replies = await Task.WhenAll(Enumerable.Range(0, 64)
                .Select(i => connection.RequestAsync(2, new byte[] { (byte)i }, ct).AsTask()));
            if ((await download).Length != 2097152 || replies.Where((b, i) => b.Length != 1 || b[0] != i).Any())
                throw new Exception("Web response correlation");
            Console.WriteLine("PASS cancelled reply, independent movement, 2 MiB map, 64 correlated web replies");
        }
        finally
        {
            traffic.Continue.TrySetResult();
            await app.StopAsync(ct);
        }
    }
}
