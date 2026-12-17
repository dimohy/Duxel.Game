using System.Buffers.Binary;
using Duxel.Game.Server;

internal static class VoiceRoomTests
{
    private sealed class Clock : TimeProvider
    {
        public long Milliseconds;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => Milliseconds;
    }

    internal static async Task Verify()
    {
        var clock = new Clock();
        var room = new GameVoiceRoom(12, 24, clock);
        var speaker = new GamePlayer("one", Guid.NewGuid());
        var ear = new GamePlayer("two", Guid.NewGuid());
        var other = new GamePlayer("three", Guid.NewGuid());
        var stale = ear with { ConnectionId = Guid.NewGuid() };
        void Position(GamePlayer p, double x, double y = 0, double z = 0) => room.Move(p, x, y, z);
        async Task Say(byte sound = 91)
        {
            clock.Milliseconds += 40;
            await room.HandleAsync(speaker, [1, sound]);
        }
        async Task Quiet(GamePlayer listener)
        {
            using var stop = new CancellationTokenSource();
            var pending = room.HandleAsync(listener, [], stop.Token);
            stop.Cancel();
            try { await pending; throw new Exception("Delivered audio to an ineligible listener."); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
        async Task Reject(GamePlayer p, byte[] request, string reason)
        {
            try { await room.HandleAsync(p, request); throw new Exception("Accepted " + reason); }
            catch (GameError e) when (e.Message == reason) { }
        }
        static void Frame(byte[] data, int level, int sample)
        {
            if (data.Length != 11 || BinaryPrimitives.ReadInt32LittleEndian(data) <= 0 ||
                data[8] != level || data[9] != 1 || data[10] != sample) throw new Exception("Wrong voice frame.");
        }
        await Reject(speaker, [1, 1], "voice_session");
        Position(speaker, -1);
        Position(ear, 11);
        Position(other, -1, 24);
        await Reject(stale, [], "voice_session");
        await Say();
        await Quiet(ear); // No replay on entry.
        await Quiet(speaker);
        await Quiet(other);
        var wait = room.HandleAsync(ear, []);
        await Reject(ear, [], "voice_poll");
        await Say();
        Frame(await wait, 255, 91);
        await Quiet(other); // Exactly 24m, including altitude.
        await Quiet(speaker); // No local echo.
        Position(ear, 17);
        await Say(12);
        Frame(await room.HandleAsync(ear, []), 128, 12);
        await Say();
        Position(ear, 23);
        await Quiet(ear);
        Position(ear, 2);
        await Say();
        Position(speaker, -22);
        await Quiet(ear);
        Position(speaker, -1);
        await Say();
        await room.HandleAsync(speaker, [0]);
        await Quiet(ear);
        Position(other, -1);
        await Say();
        Frame(await room.HandleAsync(ear, []), 255, 91);
        Frame(await room.HandleAsync(other, []), 255, 91);
        await Say();
        clock.Milliseconds += 201;
        await Quiet(ear);
        await Say();
        room.Leave(speaker);
        await Quiet(ear);
        Position(speaker, -1);
        room.Leave(stale); // A late disconnect cannot evict the live session.
        await Say();
        Frame(await room.HandleAsync(ear, []), 255, 91);
        clock.Milliseconds += 2600;
        Position(speaker, -1);
        await Say();
        Position(ear, 0);
        await Quiet(ear);
        await Reject(speaker, [2, 0], "voice_packet");
        await Reject(speaker, [0, 0], "voice_packet");
        await Reject(speaker, new byte[805], "voice_packet");
        await Reject(speaker, [1,1,1,2,1,3,1,4,1,5], "voice_packet");
        await room.HandleAsync(speaker, [1,1,1,2,1,3,1,4]);
        await Reject(speaker, [1,1,1,2,1,3,1,4], "voice_rate");
        room.Leave(speaker);
        var closing = room.HandleAsync(ear, []);
        room.Leave(ear);
        if ((await closing).Length > 0) throw new Exception("Delivered audio after leave.");
        Console.WriteLine("PASS proximity voice: session, multiple listeners, altitude, distance at both ends, mute, expiry, framing, budget and disconnect");
    }
}
