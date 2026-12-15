using System.Net;
using System.Security.Cryptography.X509Certificates;
using Duxel.Game.Server;

if (args is ["--version"])
{
    Console.WriteLine(typeof(Program).Assembly.GetName().Version?.ToString(3));
    return;
}
var builder = WebApplication.CreateBuilder(args);
string Required(string name) => builder.Configuration[name] ?? throw new ArgumentException("Missing --" + name);
string root = Path.GetFullPath(Required("data"));
if (builder.Configuration["games"] != null)
    throw new ArgumentException("Install one game per process. Use --instance name --game module.dll.");
string id = Required("instance");
var game = ServerGameModule.Load(Required("game"));

// Administrative commands never listen on a port or start a game loop.
switch (builder.Configuration["operation"] ?? "serve")
{
    case "init":
        using (GameDatabase.Open(root, id, game.Kind, create: true)) { }
        return;
    case "backup":
        using (var db = GameDatabase.Open(root, id, game.Kind)) db.Backup(Required("archive"));
        return;
    case "restore":
        GameDatabase.Restore(Required("archive"), root, id, game.Kind);
        return;
    case "serve":
        break;
    default:
        throw new ArgumentException("Use --operation init, serve, backup or restore.");
}
using var host = new GameHost(id, game, root, builder.Services);
builder.WebHost.UseUrls("http://127.0.0.1:" + int.Parse(Required("services")));
builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = 1024 * 1024);
builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
builder.Logging.AddFilter("ModelContextProtocol", LogLevel.Warning);
await using var app = builder.Build();
if (builder.Configuration["web-origin"] is { } origin)
    host.MapWebPlayers(app, new Uri(origin, UriKind.Absolute));
host.MapServices(app);
using var pem = X509Certificate2.CreateFromPemFile(Required("cert"), Required("key"));
using var cert = X509CertificateLoader.LoadPkcs12(pem.Export(X509ContentType.Pkcs12), null);
using var backups = LiveBackup.Install(builder.Configuration["backup-directory"], host.Instance);
using var stop = CancellationTokenSource.CreateLinkedTokenSource(app.Lifetime.ApplicationStopping);
var endpoint = new IPEndPoint(IPAddress.Parse(builder.Configuration["bind"] ?? "127.0.0.1"), int.Parse(Required("port")));
try
{
    await app.StartAsync(stop.Token);
    await host.RunAsync(endpoint, cert, ep => Console.WriteLine($"QUIC {ep}"), stop.Token);
}
finally
{
    stop.Cancel();
    await app.StopAsync();
}
