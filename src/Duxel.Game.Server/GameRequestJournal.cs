using static System.Buffers.Binary.BinaryPrimitives;

namespace Duxel.Game.Server;

public enum GameRequestStatus { Unknown, Applied, Replayed, Conflict }

public readonly record struct GameRequestResult(long Version, byte[] Body);

/// <summary>On Unknown or Conflict, reload current state. Never infer success from the high watermark alone.</summary>
public readonly record struct GameRequestReceipt(GameRequestStatus Status, ulong HighWatermark, GameRequestResult? Result);

public delegate GameRequestResult GameRequestHandler(GameDataUpdate data, ReadOnlySpan<byte> request);

/// <summary>
/// Optional server-side receipts. Use the authenticated player, a stable command and increasing, positive
/// numbers per player and command. The transaction must only modify this player's partition. Other writes
/// to the same state must also use Partition(player). Never perform external side effects in the handler.
/// </summary>
public sealed class GameRequestJournal(GameDatabase database, TimeProvider? clock = null)
{
    public const int Capacity = 16;
    public const int MaxRequestBytes = 1024;
    public const int MaxResponseBytes = 4096;
    public static TimeSpan Lifetime => TimeSpan.FromMinutes(10);

    // One bounded, newest-first record per player and command. The watermark survives pruning and restart.
    // [sequence:8, expiryUtcMs:8, stateVersion:8, requestLength:2, responseLength:2, request, response]
    private const int Header = 28;
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly GameDatabase _database = database ?? throw new ArgumentNullException(nameof(database));

    public static long Partition(GamePlayer player) => ReadInt64BigEndian(PlayerBytes(player));

    public GameRequestReceipt Find(GamePlayer player, byte command, ulong number, ReadOnlySpan<byte> request)
    {
        var key = Key(player, command, number, request);
        byte[] input = request.ToArray();
        return _database.Read(data => Inspect(data.Lookup(key), number, input, Now(), out _));
    }

    /// <summary>Only a number above the watermark can run the handler. A failed handler commits nothing.</summary>
    public GameRequestReceipt Apply(GamePlayer player, byte command, ulong number, ReadOnlySpan<byte> request, GameRequestHandler handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        var key = Key(player, command, number, request);
        byte[] input = request.ToArray();
        return _database.Update(ReadInt64BigEndian(key.AsSpan(2)), data =>
        {
            byte[]? previous = data.Lookup(key);
            var receipt = Inspect(previous, number, input, Now(), out int retained);
            if (number <= receipt.HighWatermark) return receipt;

            var result = handler(data, input);
            ArgumentNullException.ThrowIfNull(result.Body);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(result.Body.Length, MaxResponseBytes);
            int size = Header + input.Length + result.Body.Length;
            byte[] value = new byte[size + retained];
            WriteUInt64BigEndian(value, number);
            WriteInt64BigEndian(value.AsSpan(8), _clock.GetUtcNow().Add(Lifetime).ToUnixTimeMilliseconds());
            WriteInt64BigEndian(value.AsSpan(16), result.Version);
            WriteUInt16BigEndian(value.AsSpan(24), (ushort)input.Length);
            WriteUInt16BigEndian(value.AsSpan(26), (ushort)result.Body.Length);
            input.CopyTo(value, Header);
            result.Body.CopyTo(value, Header + input.Length);
            previous.AsSpan(0, retained).CopyTo(value.AsSpan(size));
            data.PutReceipt(key, value);
            return new GameRequestReceipt(GameRequestStatus.Applied, number, result);
        });
    }

    private long Now() => _clock.GetUtcNow().ToUnixTimeMilliseconds();

    private static GameRequestReceipt Inspect(byte[]? saved, ulong number, byte[] input, long now, out int retained)
    {
        retained = 0;
        if (saved == null) return default;
        if (saved.Length < Header) throw new InvalidDataException("Incomplete request journal.");
        ulong latest = ReadUInt64BigEndian(saved);
        ReadOnlySpan<byte> rest = saved;
        for (int count = 0; !rest.IsEmpty; count++)
        {
            if (rest.Length < Header || count >= Capacity) throw new InvalidDataException("Invalid request journal.");
            int length = ReadUInt16BigEndian(rest[24..]);
            int response = ReadUInt16BigEndian(rest[26..]);
            int size = Header + length + response;
            if (length > MaxRequestBytes || response > MaxResponseBytes || size > rest.Length)
                throw new InvalidDataException("Invalid request lengths.");
            // An expired prefix boundary also retires older entries after a clock adjustment.
            if (ReadInt64BigEndian(rest[8..]) <= now) break;
            if (ReadUInt64BigEndian(rest) == number)
            {
                if (!rest.Slice(Header, length).SequenceEqual(input)) return new(GameRequestStatus.Conflict, latest, null);
                return new(GameRequestStatus.Replayed, latest,
                    new(ReadInt64BigEndian(rest[16..]), rest.Slice(Header + length, response).ToArray()));
            }
            if (count < Capacity - 1) retained += size;
            rest = rest[size..];
        }
        return new(GameRequestStatus.Unknown, latest, null);
    }

    private static byte[] PlayerBytes(GamePlayer player)
    {
        ArgumentNullException.ThrowIfNull(player);
        if (player.Id is not { Length: 64 }) throw new ArgumentException("Expected a server player ID.", nameof(player));
        return Convert.FromHexString(player.Id);
    }

    private static byte[] Key(GamePlayer player, byte command, ulong number, ReadOnlySpan<byte> request)
    {
        ArgumentOutOfRangeException.ThrowIfZero(number);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(request.Length, MaxRequestBytes);
        return [0, 4, .. PlayerBytes(player), command];
    }
}

public sealed partial class GameDataUpdate
{
    internal void PutReceipt(byte[] key, byte[] value)
    {
        CheckAccess(mutate: true);
        _changes.Put(key, value);
        Modified = true;
    }
}
