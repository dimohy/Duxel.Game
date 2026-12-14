using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Duxel.Game;
using Duxel.Game.Server;
using Microsoft.Extensions.DependencyInjection;

using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(25));
using var key = RSA.Create(2048);
var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
var names = new SubjectAlternativeNameBuilder();
names.AddIpAddress(IPAddress.Loopback);
request.CertificateExtensions.Add(names.Build());
using var local = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(1));
using var cert = X509CertificateLoader.LoadPkcs12(local.Export(X509ContentType.Pkcs12), null);
string pin = cert.GetCertHashString(HashAlgorithmName.SHA256);
var host = new GameHost();
var services = new ServiceCollection();
host.Register("one", new Stones(), args[0], services);
host.Register("two", new Stones(), args[0], services);
var ready = new TaskCompletionSource<IPEndPoint>(TaskCreationOptions.RunContinuationsAsynchronously);
var running = host.RunAsync(new(IPAddress.Loopback, 0), cert, ep => ready.SetResult(ep), stop.Token);
if (await Task.WhenAny(ready.Task, running) == running) await running;
var endpoint = await ready.Task;
Task<GameConnection> Join(string id, GameProfile p) =>
    GameConnection.ConnectAsync("127.0.0.1", endpoint.Port, id, p, pin, stop.Token);

var profile = GameProfile.Create();
await using (var a = await Join("one", profile))
await using (var b = await Join("one", GameProfile.Create()))
await using (var c = await Join("two", profile))
{
    if ((await a.RequestAsync(1, new byte[] { 3 }))[0] != 12) throw new Exception("first move");
    try { await a.RequestAsync(1, new byte[] { 1 }); throw new Exception("out of turn"); }
    catch (GameRequestException e) when (e.Message == "not_your_turn") { }
    if ((await b.RequestAsync(1, new byte[] { 2 }))[0] != 10) throw new Exception("second move");
    var parallel = await Task.WhenAll(Enumerable.Range(0, 32).Select(_ => a.RequestAsync(2, default).AsTask()));
    if (parallel.Any(r => r[0] != 10) || (await c.RequestAsync(2, default))[0] != 15)
        throw new Exception("isolated games");
    Console.WriteLine("PASS real QUIC, player turns, 32 concurrent reads, two independent games");
}
stop.Cancel();
await running;
