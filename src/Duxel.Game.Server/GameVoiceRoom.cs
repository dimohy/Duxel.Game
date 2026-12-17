namespace Duxel.Game.Server;

/// <summary>Optional, in-memory proximity relay for one server game.
/// Call Move only after accepting the player's pose. Use a separate room per world.</summary>
public sealed class GameVoiceRoom
{
    private const int PoseTimeout = 2500, ListenTimeout = 4000, PollInterval = 1500;
    private readonly object _gate = new();
    private readonly Dictionary<string, Participant> _players = new(StringComparer.Ordinal);
    private readonly Dictionary<(long X, long Z), HashSet<Participant>> _cells = [];
    private readonly TimeProvider _clock;
    private readonly long _start;
    private int _speaker;
    public double FullVolume { get; }
    public double Range { get; }

    public GameVoiceRoom(double fullVolume, double range, TimeProvider? clock = null)
    {
        if (!double.IsFinite(range) || range <= 0) throw new ArgumentOutOfRangeException(nameof(range));
        if (!double.IsFinite(fullVolume) || fullVolume < 0 || fullVolume >= range)
            throw new ArgumentOutOfRangeException(nameof(fullVolume));
        FullVolume = fullVolume;
        Range = range;
        _clock = clock ?? TimeProvider.System;
        _start = _clock.GetTimestamp();
    }

    private long Now => (long)_clock.GetElapsedTime(_start).TotalMilliseconds;
    private readonly record struct Point(double X, double Y, double Z)
    {
        internal double Distance(Point b) => Math.Sqrt((X-b.X)*(X-b.X) + (Y-b.Y)*(Y-b.Y) + (Z-b.Z)*(Z-b.Z));
    }

    private sealed class Participant(GamePlayer player, int id)
    {
        internal readonly GamePlayer Player = player;
        internal readonly int Speaker = id;
        internal Point At;
        internal (long X, long Z) Cell;
        internal long Seen, Listening = -ListenTimeout, BudgetAt;
        internal int Budget = VoiceWire.Duration * 6;
        internal uint Sequence, Generation;
        internal readonly Queue<Frame> Inbox = new();
        internal TaskCompletionSource? Waiting;
        internal bool Polling;
    }
    private readonly record struct Frame(Participant Sender, Point Origin, long Time, uint Generation,
        uint Sequence, ReadOnlyMemory<byte> Audio, double Distance);

    /// <summary>Bind the accepted position to this connection, never just the public player id.</summary>
    public void Move(GamePlayer player, double x, double y, double z)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(z))
            throw new ArgumentException("Expected a finite position.");
        var cell = (X: checked((long)Math.Floor(x / Range)), Z: checked((long)Math.Floor(z / Range)));
        lock (_gate)
        {
            long now = Now;
            bool found = _players.TryGetValue(player.Id, out var p);
            if (p == null) _players.Add(player.Id, p = new(player, checked(++_speaker)));
            else if (p.Player.ConnectionId != player.ConnectionId) throw new GameError(409, "voice_session");
            var point = new Point(x, y, z);
            if (found && (now - p.Seen > PoseTimeout || p.At.Distance(point) >= Range))
            {
                p.Inbox.Clear();
                p.Generation++;
            }
            if (!found || p.Cell != cell)
            {
                if (found) RemoveCell(p);
                if (!_cells.TryGetValue(cell, out var group)) _cells[cell] = group = [];
                group.Add(p);
                p.Cell = cell;
            }
            p.At = point;
            p.Seen = now;
        }
    }

    private void RemoveCell(Participant p)
    {
        var group = _cells[p.Cell];
        group.Remove(p);
        if (group.Count == 0) _cells.Remove(p.Cell);
    }

    public void Leave(GamePlayer player)
    {
        lock (_gate)
        {
            if (!_players.TryGetValue(player.Id, out var p) || p.Player.ConnectionId != player.ConnectionId) return;
            _players.Remove(player.Id);
            RemoveCell(p);
            p.Generation++;
            p.Inbox.Clear();
            p.Waiting?.TrySetResult();
        }
    }

    /// <summary>Dispatch one game command. An empty request waits for speech without holding the game lock.</summary>
    public ValueTask<byte[]> HandleAsync(GamePlayer player, byte[] body, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        bool mute = body is [0];
        int count = mute ? 0 : VoiceWire.Count(body);
        if (count < 0) throw new GameError(400, "voice_packet");
        lock (_gate)
        {
            if (!_players.TryGetValue(player.Id, out var p) || p.Player.ConnectionId != player.ConnectionId)
                throw new GameError(409, "voice_session");
            long now = Now;
            if (mute)
            {
                p.Generation++;
                return ValueTask.FromResult(Array.Empty<byte>());
            }
            // A backgrounded or lagging player must send a fresh pose before exchanging audio.
            if (count == 0)
            {
                if (p.Polling) throw new GameError(409, "voice_poll");
                p.Listening = now;
                if (Drain(p, now) is { Length: > 0 } data) return ValueTask.FromResult(data);
                p.Polling = true;
                p.Waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);
                return Wait(p, p.Waiting.Task, ct);
            }
            p.Budget = (int)Math.Min(VoiceWire.Duration * 6, p.Budget + now - p.BudgetAt);
            p.BudgetAt = now;
            if (count * VoiceWire.Duration > p.Budget) throw new GameError(429, "voice_rate");
            p.Budget -= count * VoiceWire.Duration;
            if (now - p.Seen <= PoseTimeout) Publish(p, body, count, now);
            return ValueTask.FromResult(Array.Empty<byte>());
        }
    }

    private async ValueTask<byte[]> Wait(Participant p, Task signal, CancellationToken ct)
    {
        try
        {
            try { await signal.WaitAsync(TimeSpan.FromMilliseconds(PollInterval), _clock, ct).ConfigureAwait(false); }
            catch (TimeoutException) { } // No audio, so allow the client to renew its subscription.
            lock (_gate) return Drain(p, Now);
        }
        finally
        {
            lock (_gate) { p.Waiting = null; p.Polling = false; }
        }
    }

    private void Publish(Participant p, byte[] body, int count, long now)
    {
        // Index only occupied cells. The same encoded packet is shared between all listeners.
        uint first = p.Sequence;
        p.Sequence += (uint)count;
        for (int i = -1; i <= 1; i++)
        for (int j = -1; j <= 1; j++)
        {
            if (!_cells.TryGetValue((p.Cell.X + i, p.Cell.Z + j), out var group)) continue;
            foreach (var ear in group)
            {
                if (ear == p || now - ear.Seen > PoseTimeout || now - ear.Listening >= ListenTimeout) continue;
                double distance = ear.At.Distance(p.At);
                if (distance >= Range) continue;
                uint seq = first;
                for (int pos = 0; pos < body.Length;)
                {
                    int length = body[pos++];
                    if (ear.Inbox.Count == VoiceWire.ReplyLimit) ear.Inbox.Dequeue();
                    ear.Inbox.Enqueue(new(p, p.At, now, p.Generation, ++seq, body.AsMemory(pos, length), distance));
                    pos += length;
                }
                ear.Waiting?.TrySetResult();
            }
        }
    }

    private byte[] Drain(Participant ear, long now)
    {
        if (ear.Inbox.Count == 0) return [];
        if (now - ear.Seen > PoseTimeout) { ear.Inbox.Clear(); return []; }
        int size = 0;
        foreach (var f in ear.Inbox) size += VoiceWire.Header + f.Audio.Length;
        var bytes = new byte[size];
        int offset = 0;
        while (ear.Inbox.TryDequeue(out var f))
        {
            if (f.Generation != f.Sender.Generation || now - f.Time > VoiceWire.MaxAge ||
                now - f.Sender.Seen > PoseTimeout) continue;
            // Recheck both endpoints on delivery, including where the sound originated.
            double distance = Math.Max(f.Distance, Math.Max(ear.At.Distance(f.Origin), ear.At.Distance(f.Sender.At)));
            if (distance >= Range) continue;
            byte level = (byte)Math.Clamp(Math.Round(255 * (Range - distance) / (Range - FullVolume)), 1, 255);
            VoiceWire.Write(bytes.AsSpan(offset), f.Sender.Speaker, f.Sequence, level, f.Audio.Span);
            offset += VoiceWire.Header + f.Audio.Length;
        }
        return offset == size ? bytes : bytes[..offset];
    }
}
