#if NET9_0_OR_GREATER
using System.Net;
using System.Net.Quic;
using System.Net.Security;
using System.Security.Cryptography;
using System.Text;

namespace Duxel.Game;

public sealed class GameRequestException(string message) : Exception(message);

/// <summary>One player profile per server and game. The public player ID is never used for authorization.</summary>
public sealed class GameProfile
{
    private readonly byte[] _key;
    private GameProfile(byte[] key) => _key = key;
    public static GameProfile Create() => new(RandomNumberGenerator.GetBytes(32));

    public static GameProfile Open(string directory, string host, string instance)
    {
        Directory.CreateDirectory(directory);
        string name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(host + "/" + instance)));
        string path = Path.Combine(directory, name + ".player");
        if (!File.Exists(path))
        {
            string temp = path + "." + Guid.NewGuid().ToString("N");
            try
            {
                var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
                if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                using (var file = new FileStream(temp, options)) file.Write(RandomNumberGenerator.GetBytes(32));
                try { File.Move(temp, path); }
                catch (IOException) when (File.Exists(path)) { } // Another local client created the profile.
            }
            finally { File.Delete(temp); }
        }
        var key = File.ReadAllBytes(path);
        if (key.Length != 32) throw new InvalidDataException("Restore the damaged player profile.");
        return new(key);
    }

    internal byte[] Hello(string instance, ushort version) =>
        [.. _key, 0xff, (byte)version, (byte)(version >> 8), .. Encoding.ASCII.GetBytes(instance)];
}

/// <summary>Multiplex independent game requests on a single authenticated QUIC connection.</summary>
public sealed class GameConnection : IAsyncDisposable
{
    private readonly QuicConnection _transport;
    private GameConnection(QuicConnection transport) => _transport = transport;
    [System.Runtime.Versioning.SupportedOSPlatformGuard("linux")]
    [System.Runtime.Versioning.SupportedOSPlatformGuard("windows")]
    [System.Runtime.Versioning.SupportedOSPlatformGuard("macos")]
    public static bool Supported => (OperatingSystem.IsWindows() || OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()) && QuicConnection.IsSupported;

    public static Task<GameConnection> ConnectAsync(string host, int port, string instance, GameProfile profile,
        string certificateSha256, CancellationToken ct = default) =>
        ConnectAsync(host, port, instance, profile, certificateSha256, 1, ct);

    public static async Task<GameConnection> ConnectAsync(string host, int port, string instance, GameProfile profile,
        string certificateSha256, ushort protocolVersion, CancellationToken ct = default)
    {
        if (protocolVersion == 0) throw new ArgumentOutOfRangeException(nameof(protocolVersion));
        if (!Supported) throw new PlatformNotSupportedException("QUIC requires MsQuic.");
        if (instance.Length is 0 or > 40 || !instance.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-'))
            throw new ArgumentException("Use a game instance name.");
        var pin = Convert.FromHexString(certificateSha256);
        if (pin.Length != 32) throw new ArgumentException("Expected a SHA-256 certificate fingerprint.");
        var auth = new SslClientAuthenticationOptions
        {
            TargetHost = host, ApplicationProtocols = [GameWire.Alpn],
            RemoteCertificateValidationCallback = (_, cert, _, errors) => cert != null &&
                (errors & ~SslPolicyErrors.RemoteCertificateChainErrors) == 0 &&
                cert is System.Security.Cryptography.X509Certificates.X509Certificate2 leaf &&
                DateTime.Now >= leaf.NotBefore && DateTime.Now < leaf.NotAfter &&
                CryptographicOperations.FixedTimeEquals(leaf.GetCertHash(HashAlgorithmName.SHA256), pin)
        };
        var transport = await QuicConnection.ConnectAsync(new QuicClientConnectionOptions
        {
            RemoteEndPoint = new DnsEndPoint(host, port), ClientAuthenticationOptions = auth,
            DefaultCloseErrorCode = 0, DefaultStreamErrorCode = 1, IdleTimeout = TimeSpan.FromMinutes(2)
        }, ct);
        var game = new GameConnection(transport);
        var hello = profile.Hello(instance, protocolVersion);
        try { await game.RequestAsync(0, hello, ct); return game; }
        catch { await game.DisposeAsync(); throw; }
        finally { CryptographicOperations.ZeroMemory(hello); }
    }

    /// <summary>Open a reusable, sequential exchange stream for one high-frequency command.
    /// Other streams continue independently while this channel is waiting for a reply.</summary>
    public async Task<GameChannel> OpenChannelAsync(byte command, CancellationToken ct = default)
    {
        if (!Supported) throw new PlatformNotSupportedException();
        if (command == 0) throw new ArgumentOutOfRangeException(nameof(command));
        var stream = await _transport.OpenOutboundStreamAsync(QuicStreamType.Bidirectional, ct);
        try
        {
            await GameWire.WriteAsync(stream, 0, new byte[] { command }, ct);
            var (status, reply) = await GameWire.ReadAsync(stream, 512, ct);
            if (status != 0) throw new GameRequestException(Encoding.UTF8.GetString(reply));
            return new GameChannel(stream, command);
        }
        catch { await stream.DisposeAsync(); throw; }
    }

    public async ValueTask<byte[]> RequestAsync(byte command, ReadOnlyMemory<byte> body, CancellationToken ct = default)
    {
        if (!Supported) throw new PlatformNotSupportedException();
        if (body.Length > GameWire.MaxRequest) throw new ArgumentOutOfRangeException(nameof(body));
        await using var stream = await _transport.OpenOutboundStreamAsync(QuicStreamType.Bidirectional, ct);
        await GameWire.WriteAsync(stream, command, body, ct);
        stream.CompleteWrites();
        var (code, reply) = await GameWire.ReadAsync(stream, GameWire.MaxReply, ct);
        return code == 0 ? reply : throw new GameRequestException(Encoding.UTF8.GetString(reply));
    }

    public ValueTask DisposeAsync() => Supported ? _transport.DisposeAsync() : default;
}
#endif
