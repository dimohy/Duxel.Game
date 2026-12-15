using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using System.Runtime.Versioning;
using System.Net;
using System.Net.Quic;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Duxel.Game.Server;

public interface IServerGame
{
    string Kind { get; }
    ushort ProtocolVersion => 1;
    void Configure(GameInstance instance, IServiceCollection services);
    void MapServices(WebApplication app) { }
    ValueTask<byte[]> HandleAsync(GamePlayer player, byte command, byte[] body, CancellationToken ct);
    void Disconnected(GamePlayer player) { }
}

public sealed class GameInstance
{
    public string Id { get; }
    public GameDatabase Database { get; }

    internal GameInstance(string id, GameDatabase database) => (Id, Database) = (id, database);

    public string PlayerId(ReadOnlySpan<byte> agentKey)
    {
        if (agentKey.Length != 32) throw new GameError(401, "invalid_player");
        return Convert.ToHexStringLower(SHA256.HashData([.. Encoding.ASCII.GetBytes(Id), 0, .. agentKey]));
    }
}
public sealed record GamePlayer(string Id, Guid ConnectionId);
public sealed class GameError(int status, string code) : Exception(code)
{
    public int Status { get; } = status;
}

/// <summary>One installed game, transport and database. Use a separate host process for each installation.</summary>
public sealed partial class GameHost : IDisposable
{
    private readonly IServerGame _game;
    public GameInstance Instance { get; }

    public GameHost(string id, IServerGame game, string dataDirectory, IServiceCollection services, bool create = false)
    {
        if (game.ProtocolVersion == 0) throw new ArgumentException("Protocol version zero is reserved.");
        _game = game;
        Instance = new(id, GameDatabase.Open(dataDirectory, id, game.Kind, create));
        try { game.Configure(Instance, services); }
        catch { Dispose(); throw; }
    }

    public void Dispose() => Instance.Database.Dispose();
    public void MapServices(WebApplication app) => _game.MapServices(app);

    [SupportedOSPlatformGuard("linux"), SupportedOSPlatformGuard("windows"), SupportedOSPlatformGuard("macos")]
    public static bool Supported => (OperatingSystem.IsWindows() || OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()) && QuicListener.IsSupported;

    public async Task RunAsync(IPEndPoint endpoint, X509Certificate2 certificate, Action<IPEndPoint> ready, CancellationToken ct)
    {
        if (!Supported) throw new PlatformNotSupportedException("QUIC requires MsQuic.");
        var options = new QuicListenerOptions
        {
            ListenEndPoint = endpoint, ApplicationProtocols = [GameWire.Alpn],
            ConnectionOptionsCallback = (_, _, _) => Supported ? ValueTask.FromResult(new QuicServerConnectionOptions
            {
                DefaultCloseErrorCode = 0, DefaultStreamErrorCode = 1, MaxInboundUnidirectionalStreams = 0,
                MaxInboundBidirectionalStreams = GameWire.MaxStreams, IdleTimeout = TimeSpan.FromMinutes(2),
                ServerAuthenticationOptions = new SslServerAuthenticationOptions
                {
                    ServerCertificate = certificate, ApplicationProtocols = [GameWire.Alpn]
                }
            }) : throw new PlatformNotSupportedException()
        };
        await using var listener = await QuicListener.ListenAsync(options, ct);
        ready((IPEndPoint)listener.LocalEndPoint);
        var clients = new HashSet<Task>();
        try
        {
            while (!ct.IsCancellationRequested)
            {
                QuicConnection connection;
                try { connection = await listener.AcceptConnectionAsync(ct); }
                catch (Exception e) when (e is AuthenticationException or QuicException) { continue; }
                clients.RemoveWhere(task => task.IsCompleted);
                if (clients.Count >= 512) { await connection.DisposeAsync(); continue; }
                clients.Add(ServeAsync(connection, ct));
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        finally { await Task.WhenAll(clients); }
    }

    // Both transports use the same profile identity, instance check and module protocol.
    private GamePlayer? Identify(byte code, byte[] request, out string error)
    {
        try
        {
            bool versioned = request.Length >= 36 && request[32] == 0xff;
            int start = versioned ? 35 : 32;
            int version = versioned ? request[33] | request[34] << 8 : 1;
            string id = request.Length > start ? Encoding.ASCII.GetString(request, start, request.Length - start) : "";
            error = "unknown_game";
            if (code != 0 || id != Instance.Id) return null;
            error = "protocol_mismatch";
            if (_game.ProtocolVersion != version) return null;
            error = "";
            return new GamePlayer(Instance.PlayerId(SHA256.HashData(request.AsSpan(0, 32))), Guid.NewGuid());
        }
        finally { CryptographicOperations.ZeroMemory(request); }
    }

    private async Task ServeAsync(QuicConnection connection, CancellationToken ct)
    {
        if (!Supported) throw new PlatformNotSupportedException();
        await using var owned = connection;
        GamePlayer? player = null;
        var active = new HashSet<Task>();
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        try
        {
            using var hello = CancellationTokenSource.CreateLinkedTokenSource(ct);
            hello.CancelAfter(TimeSpan.FromSeconds(8));
            await using (var first = await connection.AcceptInboundStreamAsync(hello.Token))
            {
                var (code, request) = await GameWire.ReadAsync(first, 75, hello.Token);
                player = Identify(code, request, out var reason);
                if (player == null)
                {
                    await GameWire.WriteAsync(first, 1, Encoding.UTF8.GetBytes(reason), hello.Token);
                    first.CompleteWrites();
                    await first.WritesClosed.WaitAsync(hello.Token);
                    return;
                }
                await GameWire.WriteAsync(first, 0, ReadOnlyMemory<byte>.Empty, hello.Token);
                first.CompleteWrites();
            }
            while (!ct.IsCancellationRequested)
            {
                var stream = await connection.AcceptInboundStreamAsync(lifetime.Token);
                active.RemoveWhere(t => t.IsCompleted);
                active.Add(ProcessAsync(stream, _game, player, lifetime.Token));
            }
        }
        catch (Exception error) when (error is IOException or OperationCanceledException or InvalidDataException) { }
        finally
        {
            lifetime.Cancel();
            await Task.WhenAll(active);
            if (player != null) _game.Disconnected(player);
        }
    }

    private static async Task ProcessAsync(QuicStream stream, IServerGame game, GamePlayer player, CancellationToken ct)
    {
        if (!Supported) throw new PlatformNotSupportedException();
        await using var owned = stream;
        await Task.Yield(); // Never hold up stream acceptance while a module is doing synchronous work.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            var packet = await GameWire.ReadAsync(stream, GameWire.MaxRequest, deadline.Token);
            if (packet.Code == 0 && packet.Body is [> 0])
            {
                byte channel = packet.Body[0];
                await GameWire.WriteAsync(stream, 0, ReadOnlyMemory<byte>.Empty, deadline.Token);
                while (!ct.IsCancellationRequested)
                {
                    deadline.CancelAfter(TimeSpan.FromSeconds(45));
                    var message = await GameWire.ReadAsync(stream, GameWire.MaxRequest, deadline.Token);
                    if (message.Code != channel) throw new InvalidDataException("Channel command changed.");
                    deadline.CancelAfter(TimeSpan.FromSeconds(15));
                    await Reply(message.Code, message.Body);
                }
            }
            else await Reply(packet.Code, packet.Body);
            stream.CompleteWrites();
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or InvalidDataException) { }

        async Task Reply(byte code, byte[] request)
        {
            var (status, data) = await DispatchAsync(game, player, code, request, deadline.Token);
            await GameWire.WriteAsync(stream, status, data, deadline.Token);
        }
    }

    private static async ValueTask<(byte Status, byte[] Data)> DispatchAsync(IServerGame game, GamePlayer player,
        byte code, byte[] request, CancellationToken ct)
    {
        try
        {
            var data = await game.HandleAsync(player, code, request, ct);
            if (data.Length > GameWire.MaxReply) throw new GameError(413, "reply_too_large");
            return (0, data);
        }
        catch (GameError error) { return (1, Encoding.UTF8.GetBytes(error.Message)); }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            Console.Error.WriteLine($"Game command {code} failed ({error.GetType().Name}).");
            return (1, "game_error"u8.ToArray());
        }
    }
}
