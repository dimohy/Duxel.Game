using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using Duxel.Game.Server;

internal static class StorageTests
{
    private static void Expect<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new Exception("Expected " + typeof(T).Name);
    }

    internal static void CommitBeforeExit(string path)
    {
        // Leave a committed write in the WAL without running the normal close path.
        var db = GameDatabase.Open(path, "one", "stones", create: true);
        db.Update(1, data => { data.Put([8], [5]); data.Put([9], [7]); data.PutPage(3, 1, [22, 11]); return 0; });
        RequestJournalTests.CommitBeforeExit(db);
        Environment.Exit(0);
        GC.KeepAlive(db);
    }

    private static void ReadAcrossWindows(string path)
    {
        using var db = GameDatabase.Open(path, "test", "game", create: true);
        byte[][] pages = [new byte[16383], new byte[3], new byte[800], new byte[65536], new byte[1]];
        var random = new Random(42);
        db.Update(4, data => { data.PutPage(1, 1, [123]); return true; });
        db.Update(3, data =>
        {
            foreach (int i in new[] { 0, 1, 4, 2, 3 })
            {
                random.NextBytes(pages[i]);
                data.PutPage(i, 1, pages[i]);
            }
            return true;
        });
        db.Read(v =>
        {
            int seen = 0;
            v.ScanPages(3, 0, 5, 0, page =>
            {
                if (page.Slot != seen++ || !page.Data.AsSpan().SequenceEqual(pages[page.Slot]))
                    throw new Exception("Non-contiguous read mismatch.");
                if (page.Slot == 2 && v.GetPage(4, 1)?.Data is not [123]) throw new Exception("Region switch.");
                return true;
            });
            if (seen != pages.Length) throw new Exception("Short read.");
            return true;
        });

        // Backup verifies every page through the shared window. One damaged byte anywhere must stop it.
        int backups = 0;
        string Archive() => Path.Combine(path + "-backups", $"{backups++}.zip");
        db.Backup(Archive());
        foreach (string file in Directory.GetFiles(path, "*.dgm"))
        {
            var original = File.ReadAllBytes(file);
            foreach (long at in new long[] { 0, 16382, 16383, 16385, 16386, 16387, 17186, 17187, 40000, original.Length - 1 }.Where(i => i < original.Length).Distinct())
            {
                Overwrite(file, at, (byte)(original[at] ^ 1));
                Expect<InvalidDataException>(() => db.Backup(Archive()));
                Overwrite(file, at, original[at]);
            }
            using (var stream = File.OpenWrite(file)) stream.SetLength(original.Length - 1);
            Expect<InvalidDataException>(() => db.Backup(Archive()));
            using (var stream = File.OpenWrite(file)) stream.SetLength(original.Length);
            Overwrite(file, original.Length - 1, original[^1]);
        }
        db.Backup(Archive());
        Console.WriteLine($"PASS backup verification across read windows, {backups - 2} damaged files rejected");

        static void Overwrite(string file, long position, byte value)
        {
            using var stream = File.OpenWrite(file);
            stream.Position = position;
            stream.WriteByte(value);
        }
    }

    private static void Maps(string root)
    {
        ReadAcrossWindows(Path.Combine(root, "windows"));
        string data = Path.Combine(root, "data");
        string archive = Path.Combine(root, "maps.zip");
        const long region = 456;
        var original = new byte[315_123];
        new Random(14).NextBytes(original);
        using (var db = GameDatabase.Open(data, "test", "game", create: true))
        {
            db.Update(region, v =>
            {
                v.Put([3], [1]);
                v.PutPage(19, 1, [42]);
                v.PutPage(4, 1, original);
                v.PutPage(12, 1, [2, 1]);
                v.PutPage(12, 1, [2, 3]);
                if (v.GetPage(region, 12)?.Data is not [2, 3]) throw new Exception("missing staged data");
                List<int> staged = [];
                v.ScanPages(region, 0, 18, 0, p => { staged.Add(p.Slot); return true; });
                if (!staged.SequenceEqual([4, 12])) throw new Exception("staged scan");
                return 0;
            });
            long initial = original.Length + 3;
            if (db.Read(v => v.MapStorage(region)) != new GameMapStorage(initial, initial, 3))
                throw new Exception("incorrect region summary");
            string first = Directory.GetFiles(data, "*.dgm").Single();
            if (new FileInfo(first).Length != initial) throw new Exception("unexpected payload size");
            Expect<InvalidOperationException>(() => db.Update<int>(region, v =>
            {
                v.PutPage(4, 2, [99]);
                v.Delete([3]);
                throw new InvalidOperationException();
            }));
            if (new FileInfo(first).Length != initial || db.Read(v => v.Get([3])) is not [1]) throw new Exception("uncommitted map update");

            // A writer may complete and compact while an older reader still has a snapshot.
            db.Read(view =>
            {
                if (!view.GetPage(region, 4)!.Value.Data.SequenceEqual(original)) throw new Exception("initial page");
                var writer = Task.Run(() => db.Update(region, update =>
                {
                    update.PutPage(4, 2, [7, 8]);
                    update.PutPage(12, 2, []);
                    update.Put([3], [2]);
                    return true;
                }));
                if (!writer.Wait(10000) || !File.Exists(first) ||
                    !view.GetPage(region, 4)!.Value.Data.SequenceEqual(original) || view.Get([3]) is not [1])
                    throw new Exception("compaction violated snapshot isolation");
                return true;
            });
            string current = Directory.GetFiles(data, "*.dgm").Single();
            if (current == first || new FileInfo(current).Length != 3) throw new Exception("retired generation");
            db.Read(v =>
            {
                List<int> full = [], delta = [];
                v.ScanPages(region, 0, 100, 0, p => { full.Add(p.Slot); return true; });
                v.ScanPages(region, 5, 20, 1, p => { delta.Add(p.Slot); return true; });
                if (!full.SequenceEqual([4, 19]) || !delta.SequenceEqual([12]) || v.GetPage(region, 12)?.Data.Length != 0)
                    throw new Exception("deletion marker");
                return true;
            });
            Expect<ArgumentOutOfRangeException>(() => db.Update(region, v => { v.PutPage(4, 1, [5]); return 0; }));
            using (var stream = File.Open(current, FileMode.Append)) stream.Write(new byte[8000]);
            db.Backup(archive);
            using (var zip = ZipFile.OpenRead(archive))
                if (zip.Entries.Single(e => e.Name.EndsWith(".dgm")).Length != 3) throw new Exception("uncommitted tail in backup");
            db.Update(region, v => { v.PutPage(19, 3, [9, 10]); v.Put([3], [3]); return 0; });
            if (new FileInfo(current).Length != 5 || db.Read(v => v.GetPage(region, 19)?.Data) is not [9, 10])
                throw new Exception("map tail recovery");
            string copy = Path.Combine(root, "copy");
            GameDatabase.Restore(archive, copy, "test", "game");
            using var restored = GameDatabase.Open(copy, "test", "game");
            if (restored.Read(v => v.GetPage(region, 19)?.Data) is not [42] || restored.Read(v => v.Get([3])) is not [2])
                throw new Exception("backup is not a consistent snapshot");
            using (var file = File.OpenWrite(current)) { file.Position = 4; file.WriteByte(0); }
            Expect<InvalidDataException>(() => db.Read(v => v.GetPage(region, 19)));
            Expect<InvalidDataException>(() => db.Backup(Path.Combine(root, "bad.zip")));
            using (var stream = File.OpenWrite(current)) stream.SetLength(1);
        }
        Expect<InvalidDataException>(() => GameDatabase.Open(data, "test", "game"));
        Console.WriteLine("PASS region files, staged reads, rollback, concurrent compaction, deltas, tail recovery, backup consistency and map corruption");
    }

    internal static void Verify(string root)
    {
        Maps(Path.Combine(root, "maps"));
        string path = Path.Combine(root, "live");
        string zip = Path.Combine(root, "good.zip");
        string copy = Path.Combine(root, "restored");
        Expect<InvalidDataException>(() => GameDatabase.Open(path, "one", "stones"));
        using (var db = GameDatabase.Open(path, "one", "stones", create: true))
        {
            Expect<IOException>(() => GameDatabase.Open(path, "one", "stones", true));
            Expect<ArgumentException>(() => db.Update(0, view => { view.Put([0,1], [3]); return 0; }));
            Expect<InvalidDataException>(() => db.Update<int>(1, view =>
            {
                view.Put([1, 4], [3]);
                if (view.Get([1, 4]) is not [3]) throw new Exception("batch read");
                throw new InvalidDataException();
            }));
            if (db.Read(view => view.Get([1, 4])) != null) throw new Exception("aborted write became visible");
            var saved = db.Read(view => view);
            Expect<InvalidOperationException>(() => saved.Get([5]));

            db.Update(0, view =>
            {
                view.Put([2], [1]);
                view.Put([1, 1], [7]);
                view.Put([1, 3], [5]);
                view.Put([1, 2], [3]);
                view.Delete([1, 2]);
                view.Put([1, 1], [8]);
                List<int> result = [];
                view.Scan([1], (k, v) => { result.Add(v[0]); return true; });
                if (!result.SequenceEqual([8, 5])) throw new Exception("batch order");
                return 0;
            });

            using var ready = new ManualResetEventSlim();
            using var done = new ManualResetEventSlim();
            var writer = Task.Run(() =>
            {
                ready.Wait(TimeSpan.FromSeconds(10));
                db.Update(0, v => { v.Put([2], [9]); return 0; });
                done.Set();
            });
            db.Read(view =>
            {
                if (view.Get([2]) is not [1]) throw new Exception("missing");
                ready.Set();
                if (!done.Wait(TimeSpan.FromSeconds(10)) || view.Get([2]) is not [1]) throw new Exception("torn snapshot");
                return true;
            });
            writer.GetAwaiter().GetResult();
            Parallel.For(0, 64, _ => db.Update(1, view =>
            {
                int value = view.Get([5])?[0] ?? 0;
                view.Put([5], [(byte)(value + 1)]);
                return 0;
            }));
            if (db.Read(view => view.Get([5])) is not [64]) throw new Exception("lost write");
            db.Backup(zip);
            db.Update(1, view => { view.Delete([5]); return 0; });
            Expect<IOException>(() => db.Backup(zip));
            Expect<IOException>(() => GameDatabase.Restore(zip, path, "one", "stones"));
            Expect<InvalidDataException>(() => GameDatabase.Restore(zip, copy, "two", "stones"));
            GameDatabase.Restore(zip, copy, "one", "stones");
            using var check = GameDatabase.Open(copy, "one", "stones");
            if (check.Read(v => v.Get([5])) is not [64] || db.Read(v => v.Get([5])) != null)
                throw new Exception("checkpoint did not preserve independent data");
        }

        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Update))
        {
            using var file = archive.GetEntry("CURRENT")!.Open();
            file.WriteByte(0);
        }
        string broken = Path.Combine(root, "broken");
        Expect<InvalidDataException>(() => GameDatabase.Restore(zip, broken, "one", "stones"));
        if (Directory.Exists(broken)) throw new Exception("corrupt restore published");
        Expect<InvalidDataException>(() => GameDatabase.Open(path, "other", "stones"));
        Expect<InvalidDataException>(() => GameDatabase.Open(path, "one", "other"));
        string wal = Path.Combine(root, "wal");
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true };
        if (Path.GetFileNameWithoutExtension(start.FileName) == "dotnet")
            start.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
        start.ArgumentList.Add("--persist");
        start.ArgumentList.Add(wal);
        using var child = Process.Start(start)!;
        if (!child.WaitForExit(15000) || child.ExitCode != 0) throw new Exception("WAL child");
        using var reopened = GameDatabase.Open(wal, "one", "stones");
        RequestJournalTests.VerifyRecovery(reopened);
        if (!reopened.Read(view => view.Get([8]) is [5] && view.Get([9]) is [7] && view.GetPage(1, 3)?.Data is [22, 11])) throw new Exception("WAL recovery");
        Console.WriteLine("PASS DB identity, transaction rollback, ordered batch, snapshot, 64 increments, verified backup, corrupt archive rejection and WAL recovery");
    }
}
