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
    private sealed class IdleGame : IServerGame
    {
        public readonly TaskCompletionSource Continue = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource<long> Left = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Waiting;
        public string Kind => "idle";
        public void Configure(GameInstance instance, IServiceCollection services) { }
        public void Disconnected(GamePlayer player) => Left.TrySetResult(Environment.TickCount64);
        public async ValueTask<byte[]> HandleAsync(GamePlayer player, byte command, byte[] body, CancellationToken ct)
        {
            if (command != 1) return body;
            Interlocked.Increment(ref Waiting);
            await Continue.Task.WaitAsync(ct);
            return body;
        }
    }

    // Shorten the limit for silent browsers. It restarts with every message and excludes busy handlers.
    public static async Task VerifyIdle(string directory)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var game = new IdleGame();
        using var host = new GameHost("idle", game, directory, new ServiceCollection(), create: true);
        var limit = TimeSpan.FromSeconds(2);
        typeof(GameHost).GetProperty("WebIdle", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .SetValue(host, limit);
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        var origin = new Uri($"http://127.0.0.1:{port}");
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls(origin.ToString());
        await using var app = builder.Build();
        host.MapWebPlayers(app, origin);
        await app.StartAsync(stop.Token);
        await using var web = await GameConnection.ConnectWebSocketAsync(new($"ws://127.0.0.1:{port}/games/idle/socket"), "idle",
            GameProfile.Create(), ct: stop.Token);
        for (byte i = 0; i < 6; i++)
        {
            if ((await web.RequestAsync(2, new byte[] { i }, stop.Token))[0] != i) throw new Exception("Idle echo");
            await Task.Delay(500, stop.Token);
        }
        var busy = Enumerable.Range(0, 16).Select(i => web.RequestAsync(1, new byte[] { (byte)i }, stop.Token).AsTask()).ToArray();
        while (Volatile.Read(ref game.Waiting) < busy.Length) await Task.Delay(10, stop.Token);
        await Task.Delay(limit + TimeSpan.FromSeconds(1), stop.Token);
        game.Continue.SetResult();
        await Task.WhenAll(busy);
        long last = Environment.TickCount64;
        if ((await web.RequestAsync(2, new byte[] { 9 }, stop.Token))[0] != 9) throw new Exception("Disconnected while handlers were busy");
        long left = await game.Left.Task.WaitAsync(stop.Token);
        if (left - last < limit.TotalMilliseconds - 50) throw new Exception("Disconnected before the idle limit");
        await app.StopAsync(stop.Token);
        Console.WriteLine($"PASS browser idle limit restarts per message, excludes busy handlers and ends a silent session after {left - last} ms");
    }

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
