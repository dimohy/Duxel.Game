using System.Net;
using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography.X509Certificates;
using Duxel.Game.Server;

var builder = WebApplication.CreateBuilder(args);
string Required(string name) => builder.Configuration[name] ?? throw new ArgumentException("Missing --" + name);
string root = Path.GetFullPath(Required("data"));
if (builder.Configuration["games"] != null)
    throw new ArgumentException("Install one game per process. Use --instance name --game module.dll.");
string id = Required("instance");
string file = Path.GetFullPath(Required("game"));
var context = new ModuleContext(file);
Type type = context.LoadFromAssemblyPath(file).GetExportedTypes()
    .Single(t => !t.IsAbstract && typeof(IServerGame).IsAssignableFrom(t));
var game = (IServerGame)Activator.CreateInstance(type)!;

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

internal sealed class ModuleContext(string file) : AssemblyLoadContext
{
    private readonly AssemblyDependencyResolver _resolver = new(file);
    protected override Assembly? Load(AssemblyName name)
    {
        if (name.Name == typeof(IServerGame).Assembly.GetName().Name) return typeof(IServerGame).Assembly;
        var path = _resolver.ResolveAssemblyToPath(name);
        return path == null ? null : LoadFromAssemblyPath(path);
    }
    protected override nint LoadUnmanagedDll(string name)
    {
        var path = _resolver.ResolveUnmanagedDllToPath(name);
        return path == null ? 0 : LoadUnmanagedDllFromPath(path);
    }
}
