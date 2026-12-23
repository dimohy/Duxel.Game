using System.Reflection;
using Duxel.Game;

internal static class VoiceLinkTests
{
    /// <summary>Uploads of changing sizes contain complete packets in order and nothing from earlier uploads.</summary>
    internal static async Task Verify(GameConnection connection, TrafficGame server)
    {
        const BindingFlags access = BindingFlags.Instance | BindingFlags.NonPublic;
        var type = typeof(GameConnection).Assembly.GetType("Duxel.Game.GameVoiceLink", throwOnError: true)!;
        var link = type.GetConstructors(access).Single().Invoke([connection, (byte)3]);
        var submit = type.GetMethod("Submit", access)!.CreateDelegate<Action<byte[]>>(link);
        var mute = type.GetMethod("Mute", access)!.CreateDelegate<Action>(link);
        var random = new Random(8);
        var sent = new List<byte[]>();
        int next = 0, received = 0, muted = 0;
        server.Uploads.Clear();
        // Packets older than 200 ms are dropped by design, so a busy computer may need more attempts.
        for (int attempt = 0; attempt < 400 && (received < 40 || muted < 3); attempt++)
        {
            for (int i = random.Next(1, 4); i > 0; i--)
            {
                var packet = new byte[random.Next(2) == 0 ? random.Next(1, 12) : random.Next(150, 201)];
                random.NextBytes(packet);
                sent.Add(packet);
                submit(packet);
            }
            await Task.Delay(8);
            if (attempt % 6 == 5) mute();
            while (server.Uploads.TryDequeue(out var body))
            {
                if (body is [0])
                {
                    muted++;
                    continue;
                }
                for (int at = 0; at < body.Length; at += body[at] + 1)
                {
                    if (body[at] == 0 || at + 1 + body[at] > body.Length) throw new Exception("Voice framing");
                    var packet = body.AsSpan(at + 1, body[at]).ToArray();
                    next = sent.FindIndex(next, p => p.AsSpan().SequenceEqual(packet)) + 1;
                    if (next == 0) throw new Exception("Unknown or repeated voice packet");
                    received++;
                }
            }
        }
        await (Task)type.GetMethod("CloseAsync", access)!.Invoke(link, null)!;
        if (type.GetProperty("Fault", access)!.GetValue(link) is Exception fault) throw fault;
        if (received < 40 || muted < 3) throw new Exception($"Only {received} voice packets and {muted} mutes arrived");
        Console.WriteLine($"PASS {received} voice packets of changing sizes and {muted} mutes in reused uploads");
    }
}
