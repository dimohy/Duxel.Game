using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Duxel.Game;
using Duxel.Game.Server;
using Microsoft.Extensions.DependencyInjection;

if (args is ["--persist", var path])
{
    StorageTests.CommitBeforeExit(path);
    return;
}
if (args is ["--receipts", var receipts])
{
    RequestJournalTests.Verify(receipts);
    return;
}
if (args is not [var testRoot] || string.IsNullOrWhiteSpace(testRoot))
    throw new ArgumentException("Specify a fresh directory for the server tests.");
VoiceCodecTests.Verify();
await WireTests.Verify();
await VoiceRoomTests.Verify();
var modulePath = typeof(Stones).Assembly.Location;
var firstGame = ServerGameModule.Load(modulePath);
var secondGame = ServerGameModule.Load(modulePath);
if (firstGame.Kind != "stones" || secondGame.Kind != "stones" ||
    ReferenceEquals(firstGame, secondGame) || firstGame.GetType().Assembly == secondGame.GetType().Assembly)
    throw new InvalidOperationException("Each server must load its own registered game.");
try
{
    ServerGameModule.Load(typeof(IServerGame).Assembly.Location);
    throw new InvalidOperationException("Unexpected activation of an unregistered module.");
}
catch (InvalidOperationException ex) when (ex.Message.Contains("ServerGameModule.Register", StringComparison.Ordinal)) { }
Console.WriteLine("PASS explicit module registration, duplicate rejection, missing factory and independent loads");
StorageTests.Verify(Path.Combine(testRoot, "storage"));
RequestJournalTests.Verify(Path.Combine(testRoot, "receipts"));
ScanTests.Verify(Path.Combine(testRoot, "scans"));
await WebPlayerTests.VerifyIdle(Path.Combine(testRoot, "idle"));
using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(25));
using var key = RSA.Create(2048);
var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
var names = new SubjectAlternativeNameBuilder();
names.AddIpAddress(IPAddress.Loopback);
request.CertificateExtensions.Add(names.Build());
using var local = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(1));
// Reimporting the test certificate into a macOS keychain with the default
// flags prevents MsQuic from reading it. Keep the original in-memory key.
using var imported = OperatingSystem.IsMacOS() ? null : X509CertificateLoader.LoadPkcs12(local.Export(X509ContentType.Pkcs12), null);
var cert = imported ?? local;
string pin = cert.GetCertHashString(HashAlgorithmName.SHA256);
var traffic = new TrafficGame();
var hosts = new Dictionary<string, GameHost>();
var ports = new Dictionary<string, int>();
var servers = new List<Task>();
foreach (var (id, module) in new (string, IServerGame)[] { ("one", new Stones()), ("two", new Stones()), ("traffic", traffic) })
{
    var host = new GameHost(id, module, Path.Combine(testRoot, id), new ServiceCollection(), create: true);
    hosts.Add(id, host);
    var ready = new TaskCompletionSource<IPEndPoint>(TaskCreationOptions.RunContinuationsAsynchronously);
    var running = host.RunAsync(new(IPAddress.Loopback, 0), cert, ep => ready.SetResult(ep), stop.Token);
    if (await Task.WhenAny(ready.Task, running) == running) await running;
    ports[id] = (await ready.Task).Port;
    servers.Add(running);
}
Task<GameConnection> Join(string id, GameProfile p) =>
    GameConnection.ConnectAsync("127.0.0.1", ports[id], id, p, pin, stop.Token);
var endpoint = new IPEndPoint(IPAddress.Loopback, ports["one"]);
var profile = GameProfile.Create();
await using (var a = await Join("one", profile))
await using (var b = await Join("one", GameProfile.Create()))
await using (var c = await Join("two", profile))
{
    if ((await a.RequestAsync(1, new byte[] { 3 }))[0] != 12) throw new Exception("first move");
    await WebPlayerTests.Verify(hosts["one"], profile, Path.Combine(testRoot, "web"), stop.Token);
    try { await a.RequestAsync(1, new byte[] { 1 }); throw new Exception("out of turn"); }
    catch (GameRequestException e) when (e.Message == "not_your_turn") { }
    if ((await b.RequestAsync(1, new byte[] { 2 }))[0] != 10) throw new Exception("second move");
    var parallel = await Task.WhenAll(Enumerable.Range(0, 32).Select(_ => a.RequestAsync(2, default).AsTask()));
    if (parallel.Any(r => r[0] != 10) || (await c.RequestAsync(2, default))[0] != 15)
        throw new Exception("isolated games");
    try
    {
        await using var incompatible = await GameConnection.ConnectAsync("127.0.0.1", endpoint.Port, "one", profile, pin, 2, stop.Token);
        throw new Exception("Unsupported game protocol was accepted");
    }
    catch (GameRequestException ex) when (ex.Message == "protocol_mismatch") { }
    try
    {
        await using var otherGame = await GameConnection.ConnectAsync("127.0.0.1", ports["one"], "two", profile, pin, stop.Token);
        throw new Exception("A second game was reachable on the first server");
    }
    catch (GameRequestException ex) when (ex.Message == "unknown_game") { }
    await using var channel = await a.OpenChannelAsync(2, stop.Token);
    for (int i = 0; i < 100; i++)
        if ((await channel.ExchangeAsync(default, stop.Token))[0] != 10) throw new Exception("Channel state");
    Console.WriteLine("PASS reject incompatible module versions and reuse a QUIC stream for 100 messages");
    Console.WriteLine("PASS real QUIC, player turns, 32 concurrent reads, two independent games");
}
await using (var g = await Join("traffic", profile))
await using (var lane = await g.OpenChannelAsync(2, stop.Token))
{
    await SpeechTests.Verify(g, traffic);
    await VoiceLinkTests.Verify(g, traffic);
    var download = g.RequestAsync(1, default, stop.Token).AsTask();
    await traffic.Started.Task.WaitAsync(stop.Token);
    var pulse = await lane.ExchangeAsync(new byte[] { 7 }, stop.Token);
    if (pulse[0] != 7 || download.IsCompleted) throw new Exception("Blocked by a slow handler.");
    traffic.Continue.TrySetResult();
    if ((await download).Length != 2097152) throw new Exception("Incomplete snapshot");
    async Task<double[]> Measure(bool simultaneous)
    {
        double[] samples = new double[250];
        using var done = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        int count = 0;
        async Task Read()
        {
            while (!done.IsCancellationRequested)
            {
                var body = await g.RequestAsync(1, default, stop.Token);
                if (body.Length != 2097152) throw new Exception("Snapshot size");
                count++;
            }
        }
        var bulk = simultaneous ? Read() : Task.CompletedTask;
        for (int i = 0; i < samples.Length; i++)
        {
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            var value = await lane.ExchangeAsync(new byte[] { (byte)i }, stop.Token);
            samples[i] = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if (value[0] != (byte)i) throw new Exception("Unordered response");
            await Task.Delay(1, stop.Token);
        }
        done.Cancel();
        await bulk;
        if (simultaneous && count == 0) throw new Exception("No concurrent downloads");
        Array.Sort(samples);
        Console.WriteLine($"PASS loopback QUIC {samples.Length} probes with {count} × 2 MiB replies, ms median={samples[124]:F3} p95={samples[237]:F3} p99={samples[247]:F3}");
        return samples;
    }
    await Measure(false);
    await Measure(true);
}
stop.Cancel();
await Task.WhenAll(servers);
foreach (var host in hosts.Values) host.Dispose();
using (var restart = new GameHost("one", new Stones(), Path.Combine(testRoot, "one"), new ServiceCollection()))
    if (restart.Instance.Database.Read(db => db.Get([1])) is not [10, 0]) throw new Exception("Game did not persist");

internal sealed class TrafficGame : IServerGame
{
    public int VoicePackets;
    internal readonly System.Collections.Concurrent.ConcurrentQueue<byte[]> Uploads = new();
    internal readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal readonly TaskCompletionSource Continue = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly byte[] _snapshot = new byte[2097152];
    public string Kind => "traffic";
    public void Configure(GameInstance instance, IServiceCollection services) { }
    public async ValueTask<byte[]> HandleAsync(GamePlayer player, byte command, byte[] body, CancellationToken ct)
    {
        if (command == 2) return body;
        if (command == 3)
        {
            if (body.Length != 0) Uploads.Enqueue(body);
            if (body.Length == 0) await Task.Delay(40, ct);
            else if (body is not [0]) Interlocked.Increment(ref VoicePackets);
            return [];
        }
        Started.TrySetResult();
        await Continue.Task.WaitAsync(ct);
        return _snapshot;
    }
}

internal static class TestGameRegistration
{
    [System.Runtime.CompilerServices.ModuleInitializer]
    internal static void Initialize()
    {
        if (!ServerGameModule.Register(static () => new Stones())) return;
        try
        {
            ServerGameModule.Register(static () => new TrafficGame());
            throw new InvalidOperationException("The module accepted a second factory.");
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("exactly one game", StringComparison.Ordinal)) { }
    }
}
