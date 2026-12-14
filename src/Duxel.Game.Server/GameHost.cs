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
    void Configure(GameInstance instance, IServiceCollection services);
    void MapServices(WebApplication app) { }
    ValueTask<byte[]> HandleAsync(GamePlayer player, byte command, byte[] body, CancellationToken ct);
    void Disconnected(GamePlayer player) { }
}

public sealed record GameInstance(string Id, string DataDirectory)
{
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

/// <summary>Register trusted modules before starting the server. No game rules live in the host.</summary>
public sealed class GameHost
{
    private readonly Dictionary<string, IServerGame> _games = new(StringComparer.Ordinal);
    public void Register(string id, IServerGame game, string dataRoot, IServiceCollection services)
    {
        if (id.Length is 0 or > 40 || !id.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-') ||
            _games.ContainsKey(id) || _games.Values.Contains(game))
            throw new ArgumentException("Each game needs a distinct instance and a unique lowercase ID.");
        string path = Directory.CreateDirectory(Path.Combine(dataRoot, "instance-" + id)).FullName;
        string marker = Path.Combine(path, "kind");
        if (!File.Exists(marker)) File.WriteAllText(marker, game.Kind);
        if (File.ReadAllText(marker) != game.Kind) throw new InvalidOperationException("Game storage belongs to another module.");
        game.Configure(new(id, path), services);
        _games.Add(id, game);
    }

    public void MapServices(WebApplication app)
    {
        foreach (var game in _games.Values) game.MapServices(app);
    }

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

    private async Task ServeAsync(QuicConnection connection, CancellationToken ct)
    {
        if (!Supported) throw new PlatformNotSupportedException();
        await using var owned = connection;
        GamePlayer? player = null;
        IServerGame? game = null;
        var active = new HashSet<Task>();
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        try
        {
            using var hello = CancellationTokenSource.CreateLinkedTokenSource(ct);
            hello.CancelAfter(TimeSpan.FromSeconds(8));
            await using (var first = await connection.AcceptInboundStreamAsync(hello.Token))
            {
                var (code, request) = await GameWire.ReadAsync(first, 72, hello.Token);
                string id = request.Length > 32 ? Encoding.ASCII.GetString(request, 32, request.Length - 32) : "";
                if (code != 0 || !_games.TryGetValue(id, out game))
                {
                    await GameWire.WriteAsync(first, 1, "unknown_game"u8.ToArray(), hello.Token);
                    first.CompleteWrites();
                    await first.WritesClosed.WaitAsync(hello.Token);
                    return;
                }
                string playerId = new GameInstance(id, "").PlayerId(SHA256.HashData(request.AsSpan(0, 32)));
                CryptographicOperations.ZeroMemory(request);
                player = new(playerId, Guid.NewGuid());
                await GameWire.WriteAsync(first, 0, ReadOnlyMemory<byte>.Empty, hello.Token);
                first.CompleteWrites();
            }
            while (!ct.IsCancellationRequested)
            {
                var stream = await connection.AcceptInboundStreamAsync(lifetime.Token);
                active.RemoveWhere(t => t.IsCompleted);
                active.Add(ProcessAsync(stream, game, player, lifetime.Token));
            }
        }
        catch (Exception error) when (error is IOException or OperationCanceledException or InvalidDataException) { }
        finally
        {
            lifetime.Cancel();
            await Task.WhenAll(active);
            if (player != null) game!.Disconnected(player);
        }
    }

    private static async Task ProcessAsync(QuicStream stream, IServerGame game, GamePlayer player, CancellationToken ct)
    {
        if (!Supported) throw new PlatformNotSupportedException();
        await using var owned = stream;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            var (code, request) = await GameWire.ReadAsync(stream, GameWire.MaxRequest, deadline.Token);
            byte status = 0;
            byte[] data;
            try
            {
                data = await game.HandleAsync(player, code, request, deadline.Token);
                if (data.Length > GameWire.MaxReply) throw new GameError(413, "reply_too_large");
            }
            catch (GameError error) { status = 1; data = Encoding.UTF8.GetBytes(error.Message); }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                Console.Error.WriteLine($"Game command {code} failed ({error.GetType().Name}).");
                status = 1;
                data = "game_error"u8.ToArray();
            }
            await GameWire.WriteAsync(stream, status, data, deadline.Token);
            stream.CompleteWrites();
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or InvalidDataException) { }
    }
}
