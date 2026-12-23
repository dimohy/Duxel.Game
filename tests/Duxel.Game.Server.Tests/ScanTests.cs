using Duxel.Game.Server;

internal static class ScanTests
{
    private sealed class ByteOrder : IComparer<byte[]>
    {
        public int Compare(byte[]? a, byte[]? b) => a.AsSpan().SequenceCompareTo(b);
    }

    /// <summary>Scans of one view share an iterator. Compare them with a sorted in-memory copy.</summary>
    internal static void Verify(string path)
    {
        var random = new Random(33);
        var model = new SortedDictionary<byte[], byte[]>(new ByteOrder());
        using var db = GameDatabase.Open(path, "scan", "game", create: true);
        byte[] Key(int length)
        {
            var key = new byte[length];
            random.NextBytes(key);
            for (int i = 0; i < length; i++) key[i] = (byte)(1 + key[i] % 5);
            if (random.Next(6) == 0) key[^1] = 255;
            return key;
        }
        void Change(GameDataUpdate update, SortedDictionary<byte[], byte[]> target)
        {
            for (int i = 0; i < 80; i++)
            {
                var key = Key(random.Next(1, 5));
                if (random.Next(4) == 0)
                {
                    update.Delete(key);
                    target.Remove(key);
                }
                else
                {
                    var value = new byte[random.Next(12)];
                    random.NextBytes(value);
                    update.Put(key, value);
                    target[key] = value;
                }
            }
        }
        void Compare(GameDataView view, SortedDictionary<byte[], byte[]> expected)
        {
            for (int i = 0; i < 40; i++)
            {
                var prefix = Key(random.Next(1, 4));
                byte[]? start = random.Next(3) == 0 ? [.. prefix, .. Key(random.Next(1, 3))] : null;
                int limit = random.Next(3) == 0 ? random.Next(1, 4) : int.MaxValue;
                var want = expected.Where(p => p.Key.AsSpan().StartsWith(prefix) &&
                    (start == null || p.Key.AsSpan().SequenceCompareTo(start) >= 0)).Take(limit).ToArray();
                var got = new List<(byte[] Key, byte[] Value)>();
                view.Scan(prefix, (key, value) =>
                {
                    got.Add((key.ToArray(), value.ToArray()));
                    return got.Count < limit;
                }, start);
                if (got.Count != want.Length || got.Where((p, n) => !p.Key.SequenceEqual(want[n].Key) || !p.Value.SequenceEqual(want[n].Value)).Any())
                    throw new Exception("Scan mismatch");
            }
        }
        static void Interrupt(GameDataView view, byte[] prefix)
        {
            bool failed = false;
            try { view.Scan(prefix, (_, _) => throw new TimeoutException()); }
            catch (TimeoutException) { failed = true; }
            if (!failed) throw new Exception("Expected an interrupted scan");
            try { view.Scan(prefix, (_, _) => { view.Scan(prefix, (_, _) => true); return true; }); }
            catch (InvalidOperationException) { return; }
            throw new Exception("Nested scan accepted");
        }

        db.Update(1, update => { update.Put([3], [1]); return 0; });
        model[[3]] = [1];
        for (int round = 0; round < 30; round++)
        {
            db.Update(1, update =>
            {
                Change(update, model);
                Compare(update, model);
                update.Put([3], [1]);
                model[[3]] = [1];
                Interrupt(update, [3]);
                Change(update, model);
                Compare(update, model);
                update.Put([3], [1]);
                model[[3]] = [1];
                return 0;
            });
            var before = new SortedDictionary<byte[], byte[]>(model, model.Comparer);
            db.Read(view =>
            {
                Compare(view, before);
                Interrupt(view, [3]);
                // Commits made after the first scan stay invisible to the later ones.
                var writer = Task.Run(() => db.Update(2, update =>
                {
                    Change(update, model);
                    update.Put([3], [1]);
                    model[[3]] = [1];
                    return 0;
                }));
                if (!writer.Wait(10000)) throw new Exception("Writer blocked by a reader");
                Compare(view, before);
                return 0;
            });
            db.Read(view => { Compare(view, model); return 0; });
        }
        GameDataView? closed = null;
        try { db.Read<int>(view => { closed = view; Interrupt(view, [3]); throw new TimeoutException(); }); }
        catch (TimeoutException) { }
        try { closed!.Scan([3], (_, _) => true); }
        catch (InvalidOperationException)
        {
            Console.WriteLine("PASS repeated scans match a sorted copy with staged changes, snapshots, early exits and exceptions");
            return;
        }
        throw new Exception("Closed view scanned");
    }
}
