using System.Net;
using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography.X509Certificates;
using Duxel.Game.Server;

var builder = WebApplication.CreateBuilder(args);
string Required(string name) => builder.Configuration[name] ?? throw new ArgumentException("Missing --" + name);
string root = Path.GetFullPath(Required("data"));
var host = new GameHost();
var modules = new Dictionary<string, Type>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
foreach (var spec in Required("games").Split(','))
{
    if (spec.Split('=', 2) is not [var id, var path]) throw new ArgumentException("Use --games name=module.dll[,name=module.dll]");
    string file = Path.GetFullPath(path);
    if (!modules.TryGetValue(file, out var type))
    {
        var context = new ModuleContext(file);
        type = context.LoadFromAssemblyPath(file).GetExportedTypes()
            .Single(t => !t.IsAbstract && typeof(IServerGame).IsAssignableFrom(t));
        modules.Add(file, type);
    }
    host.Register(id, (IServerGame)Activator.CreateInstance(type)!, root, builder.Services);
}
builder.WebHost.UseUrls("http://127.0.0.1:" + int.Parse(Required("services")));
builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = 1024 * 1024);
builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
builder.Logging.AddFilter("ModelContextProtocol", LogLevel.Warning);
await using var app = builder.Build();
host.MapServices(app);
using var pem = X509Certificate2.CreateFromPemFile(Required("cert"), Required("key"));
using var cert = X509CertificateLoader.LoadPkcs12(pem.Export(X509ContentType.Pkcs12), null);
using var stop = CancellationTokenSource.CreateLinkedTokenSource(app.Lifetime.ApplicationStopping);
var endpoint = new IPEndPoint(IPAddress.Parse(builder.Configuration["bind"] ?? "127.0.0.1"), int.Parse(Required("port")));
var transport = host.RunAsync(endpoint, cert, ep => Console.WriteLine($"QUIC {ep}"), stop.Token);
try
{
    await app.StartAsync(stop.Token);
    await transport;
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
