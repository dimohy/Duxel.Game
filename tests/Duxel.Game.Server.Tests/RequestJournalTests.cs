using Duxel.Game.Server;

internal static class RequestJournalTests
{
    private static readonly GamePlayer Owner = new(new string('a', 64), Guid.NewGuid());
    private static GamePlayer Reconnect() => Owner with { ConnectionId = Guid.NewGuid() };
    private static GameRequestResult Never(GameDataUpdate _, ReadOnlySpan<byte> body) =>
        throw new InvalidOperationException("The request must not run twice.");

    internal static void CommitBeforeExit(GameDatabase database)
    {
        new GameRequestJournal(database).Apply(Owner, 1, 1, [2], (data, input) =>
        {
            data.Put([42], input.ToArray());
            return new(3, [4]);
        });
    }

    internal static void VerifyRecovery(GameDatabase database)
    {
        var previous = new GameRequestJournal(database).Apply(Reconnect(), 1, 1, [2], Never);
        Check(previous is { Status: GameRequestStatus.Replayed, Result: { Version: 3, Body: [4] } }
              && database.Read(view => view.Get([42]) is [2]), "Missing state or receipt in WAL.");
    }

    private sealed class Clock : TimeProvider
    {
        internal DateTimeOffset Now = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    public static void Verify(string path)
    {
        var time = new Clock();
        int applied = 0;
        GameRequestResult Add(GameDataUpdate data, ReadOnlySpan<byte> payload)
        {
            Interlocked.Increment(ref applied);
            byte value = checked((byte)((data.Get([1])?[0] ?? 0) + payload[0]));
            data.Put([1], [value]);
            return new(value + 100, [value]);
        }

        using (var db = GameDatabase.Open(path, "one", "stones", create: true))
        {
            var journal = new GameRequestJournal(db, time);
            Expect<OperationCanceledException>(() => journal.Apply(Owner, 2, 1, [3], (data, _) =>
            {
                data.Put([1], [10]);
                throw new OperationCanceledException();
            }));
            Expect<ArgumentOutOfRangeException>(() => journal.Apply(Owner, 2, 1, [3], (data, _) =>
            {
                data.Put([1], [10]);
                return new(0, new byte[GameRequestJournal.MaxResponseBytes + 1]);
            }));
            Expect<ArgumentOutOfRangeException>(() => journal.Apply(Owner, 2, 1, new byte[GameRequestJournal.MaxRequestBytes + 1], Never));
            Expect<ArgumentOutOfRangeException>(() => journal.Apply(Owner, 2, 0, [], Never));
            Expect<ArgumentException>(() => journal.Apply(new("bad", Guid.NewGuid()), 2, 1, [], Never));
            Check(journal.Find(Owner, 2, 1, [3]) == default && db.Read(v => v.Get([1]) == null), "Failed updates left state.");
            var replies = new GameRequestReceipt[20];
            Parallel.For(0, replies.Length, i => replies[i] = journal.Apply(Reconnect(), 2, 1, [3], Add));
            Check(applied == 1 && replies.Count(r => r.Status == GameRequestStatus.Applied) == 1 &&
                  replies.Count(r => r.Status == GameRequestStatus.Replayed) == 19 &&
                  replies.All(r => r.Result is { Version: 103, Body: [3] }), "Concurrent duplicate.");
            // Discard this response before reconnecting.
            journal.Apply(Owner, 2, 2, [1], Add);
        }

        using var reopened = GameDatabase.Open(path, "one", "stones");
        var next = new GameRequestJournal(reopened, time);
        Check(next.Find(Reconnect(), 2, 2, [1]) is { Status: GameRequestStatus.Replayed, Result: { Version: 104, Body: [4] } }, "Lost reply.");
        Check(next.Apply(Reconnect(), 2, 1, [3], Never) is { HighWatermark: 2, Result: { Version: 103, Body: [3] } }, "Older receipt.");
        Check(next.Apply(Owner, 2, 2, [2], Never) is { Status: GameRequestStatus.Conflict, Result: null }, "Payload conflict.");
        // Deliberately collide on the lock stripe. The full identity still isolates receipts.
        var other = Owner with { Id = Owner.Id[..63] + "b" };
        Check(next.Find(other, 2, 2, [1]) == default && next.Find(Owner, 3, 2, [1]) == default, "Scope leak.");
        Check(next.Apply(other, 2, 2, [1], (data, _) => { data.Put([2], [1]); return new(1, []); }).Status == GameRequestStatus.Applied, "Other player.");
        Check(next.Apply(Owner, 3, 2, [1], (data, _) => { data.Put([3], [1]); return new(1, []); }).Status == GameRequestStatus.Applied, "Other action.");
        for (ulong n = 3; n <= GameRequestJournal.Capacity + 1; n++) next.Apply(Owner, 2, n, [1], Add);
        Check(next.Apply(Owner, 2, 1, [3], Never).Status == GameRequestStatus.Unknown &&
              next.Find(Owner, 2, 2, [1]).Status == GameRequestStatus.Replayed, "Count limit.");
        time.Now += GameRequestJournal.Lifetime;
        const ulong last = GameRequestJournal.Capacity + 1;
        Check(next.Apply(Owner, 2, last, [1], Never) is { Status: GameRequestStatus.Unknown, HighWatermark: last, Result: null }, "Expiry.");
        Check(next.Apply(Owner, 2, last + 2, [1], Add).Status == GameRequestStatus.Applied &&
              next.Apply(Owner, 2, last + 1, [1], Never).Status == GameRequestStatus.Unknown &&
              next.Find(Owner, 2, last, [1]).Status == GameRequestStatus.Unknown, "Stale retry.");
        Check(reopened.Read(v => v.Get([1])![0]) == applied + 2, "Wrong final value.");
        Console.WriteLine("PASS request journal, rollback, lost response, 20 concurrent submissions, identity, command, payload, count, expiry and restart");
    }

    private static void Check(bool pass, string detail)
    {
        if (!pass) throw new Exception(detail);
    }

    private static void Expect<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new Exception($"Expected {typeof(T).Name}.");
    }
}
