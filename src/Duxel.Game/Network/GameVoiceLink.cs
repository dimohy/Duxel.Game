using System.Threading.Channels;

namespace Duxel.Game;

// The game and render threads never wait for an audio reply. A long poll is
// independent of both speaking and gameplay, and coalesces simultaneous speakers.
internal sealed class GameVoiceLink
{
    private readonly record struct Packet(long At, byte[] Bytes);
    private readonly Channel<Packet> _outbox = Queue(VoiceWire.UploadLimit);
    private readonly Channel<Packet> _inbox = Queue(8);
    private readonly CancellationTokenSource _stop = new();
    private readonly GameConnection _connection;
    private readonly byte _command;
    private readonly Task _send, _receive;
    private volatile Exception? _fault;
    private int _generation;
    internal Exception? Fault => _fault;

    private static Channel<Packet> Queue(int capacity) => Channel.CreateBounded<Packet>(
        new BoundedChannelOptions(capacity) { FullMode = BoundedChannelFullMode.DropOldest, SingleWriter = true });

    internal GameVoiceLink(GameConnection connection, byte command)
    {
        if (command == 0) throw new ArgumentOutOfRangeException(nameof(command));
        _connection = connection;
        _command = command;
        _receive = Run(Receive);
        _send = Run(Send);
    }

    private async Task Run(Func<CancellationToken, Task> loop)
    {
        try { await loop(_stop.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!_stop.IsCancellationRequested)
            {
                _fault = error;
                _stop.Cancel();
            }
        }
    }

    internal void Submit(byte[] packet) => _outbox.Writer.TryWrite(new(Environment.TickCount64, packet));

    internal void Mute()
    {
        Interlocked.Increment(ref _generation);
        while (_outbox.Reader.TryRead(out _)) { }
        Submit([]);
    }

    internal byte[]? Read()
    {
        while (_inbox.Reader.TryRead(out var item))
            if (Environment.TickCount64 - item.At <= VoiceWire.MaxAge) return item.Bytes;
        return null;
    }

    private async Task Receive(CancellationToken ct)
    {
        await using var channel = await _connection.OpenChannelAsync(_command, ct).ConfigureAwait(false);
        while (!ct.IsCancellationRequested)
        {
            var bytes = await channel.ExchangeAsync(ReadOnlyMemory<byte>.Empty, ct).ConfigureAwait(false);
            if (bytes.Length != 0) _inbox.Writer.TryWrite(new(Environment.TickCount64, bytes));
        }
    }

    private async Task Send(CancellationToken ct)
    {
        GameChannel? channel = null;
        long last = 0;
        // Each exchange finishes before the next upload is written.
        var body = new byte[(VoiceWire.PacketLimit + 1) * VoiceWire.UploadLimit];
        try
        {
            while (await _outbox.Reader.WaitToReadAsync(ct).ConfigureAwait(false))
            {
                // Reopen before the host closes an idle stream. Never send dummy speech to keep it alive.
                if (channel == null || Environment.TickCount64 - last > 20000)
                {
                    if (channel != null) await channel.DisposeAsync().ConfigureAwait(false);
                    channel = await _connection.OpenChannelAsync(_command, ct).ConfigureAwait(false);
                }
                int generation = Volatile.Read(ref _generation);
                int used = 0, count = 0;
                while (count < VoiceWire.UploadLimit && _outbox.Reader.TryRead(out var item))
                {
                    if (item.Bytes.Length == 0) { used = 1; body[0] = 0; break; }
                    if (Environment.TickCount64 - item.At > VoiceWire.MaxAge) continue;
                    body[used++] = (byte)item.Bytes.Length;
                    item.Bytes.CopyTo(body, used);
                    used += item.Bytes.Length;
                    count++;
                }
                if (used == 0 || generation != Volatile.Read(ref _generation)) continue;
                last = Environment.TickCount64;
                try { await channel.ExchangeAsync(body.AsMemory(0, used), ct).ConfigureAwait(false); }
                catch (GameRequestException error) when (error.Message == "voice_rate")
                {
                    await Task.Delay(VoiceWire.Duration, ct).ConfigureAwait(false);
                }
            }
        }
        finally { if (channel != null) await channel.DisposeAsync().ConfigureAwait(false); }
    }

    internal async Task CloseAsync()
    {
        _stop.Cancel();
        await Task.WhenAll(_send, _receive).ConfigureAwait(false);
        _stop.Dispose();
    }
}
