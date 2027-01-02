using Duxel.Core;
using Duxel.Game;
using System.Numerics;

internal static partial class Program
{
    private sealed class RegionAsset(string name, int owner) : IDisposable
    {
        public string Name => name;
        public int Releases { get; private set; }
        public void Dispose()
        {
            if (Environment.CurrentManagedThreadId != owner || ++Releases != 1)
                throw new InvalidOperationException($"Wrong thread or duplicate release for {name}.");
        }
    }

    private static void RegionTests()
    {
        int thread = Environment.CurrentManagedThreadId;
        var assets = new List<RegionAsset>();
        RegionAsset Create(string name)
        {
            var item = new RegionAsset(name, thread);
            assets.Add(item);
            return item;
        }
        var late = new TaskCompletionSource<RegionAsset>();
        var ending = new TaskCompletionSource<RegionAsset>();
        CancellationToken lateToken = default, endToken = default;
        Task<RegionAsset> Prepare(string name, CancellationToken cancel)
        {
            if (name == "fail") throw new IOException();
            if (name == "late") { lateToken = cancel; return late.Task; }
            if (name == "ending") { endToken = cancel; return ending.Task; }
            if (name == "async fail") return Task.FromException<RegionAsset>(new IOException());
            return Task.FromResult(Create(name));
        }
        using var regions = new RegionWorkQueue<int, string, RegionAsset, RegionAsset>(Prepare, (_, data) =>
        {
            if (data.Name == "upload") throw new InvalidDataException();
            if (thread != Environment.CurrentManagedThreadId || data.Name is "late" or "ending")
                throw new Exception("Invalid attach.");
            return Create(data.Name);
        });
        const int scene = 0;
        long a = regions.Request(scene, "A");
        Check(regions.Process() == 1 && regions.PublishedRevision(scene) == a, "A is ready");
        var original = regions.Visible(scene)!;
        foreach (string failure in new[] { "fail", "async fail", "upload" })
        {
            regions.Request(scene, failure);
            Check(regions.Process() == 0 && regions.Visible(scene) == original && original.Releases == 0 &&
                  regions.LastError(scene) != null && regions.Current(scene) == null, $"{failure} keeps A visible without stale collision");
        }
        regions.Request(scene, "B");
        Check(regions.Process() == 1 && original.Releases == 1 && regions.Current(scene)?.Name == "B" &&
              regions.LastError(scene) == null, "Retry publishes B before retiring A");
        regions.Request(scene, "late");
        Check(regions.Process() == 0 && regions.Visible(scene)?.Name == "B" && regions.Current(scene) == null, "Keep B while loading");
        long c = regions.Request(scene, "C");
        Check(lateToken.IsCancellationRequested && regions.Process() == 1 && regions.Current(scene)?.Name == "C", "C overtakes slow job");
        var stale = Create("late");
        Task.Run(() => late.SetResult(stale)).GetAwaiter().GetResult();
        Check(regions.Process() == 0 && regions.PublishedRevision(scene) == c && regions.DiscardedCount == 1 && stale.Releases == 1,
            "Late data released once on the render thread");
        Throws<InvalidOperationException>(() => Task.Run(() => regions.Process()).GetAwaiter().GetResult(), "Reject cross-thread attachment");
        regions.Request(scene, "ending");
        regions.Process();
        regions.Request(1, "never");
        Check(!regions.TryClose() && endToken.IsCancellationRequested && regions.WaitingCount == 0, "Shutdown cancels work without blocking");
        Throws<ObjectDisposedException>(() => regions.Request(scene, "after exit"), "Closed queue rejects requests");
        ending.SetResult(Create("ending"));
        Check(regions.TryClose() && regions.TryClose() && assets.All(a => a.Releases == 1), "Shutdown releases every asset exactly once");
        RegionEditTests();
    }

    private readonly record struct RoomEdit(int Wall, bool DoorClosed, int LampRoom, bool Power);

    private static void RegionEditTests()
    {
        // This small reference model belongs to the fixture. The scheduler knows nothing about lighting.
        static int Light(int key, RoomEdit edit) => !edit.Power || (edit.DoorClosed && edit.LampRoom != key)
            ? 0 : edit.Wall * (key == edit.LampRoom ? 2 : 1);
        using var actual = new UiLightGrid(new(1, 12, 4, 4));
        using var expected = new UiLightGrid(new(1, 12, 4, 4));
        actual.Follow(0, new(6, 2, 2), new UiCellBox3D[3]);
        expected.Follow(0, new(6, 2, 2), new UiCellBox3D[3]);
        var window = actual.Window(0);
        static UiLightCell Cell(int x, int y, int z, RoomEdit edit)
        {
            if (edit.DoorClosed && (x == 4 || x == 8) && y < 3) return default;
            float power = Light(x / 4, edit) / (1 + z);
            return new(new(power, power * .5f, power * .2f), 1, Vector3.UnitY, 0);
        }
        bool SameAsFullRebuild(RoomEdit edit)
        {
            var all = new UiLightCell[12 * 4 * 4];
            for (int i = 0; i < all.Length; ++i) all[i] = Cell(i % 12, i / 12 % 4, i / 48, edit);
            expected.Write(0, window, all);
            expected.Read(0, window, all);
            var observed = new UiLightCell[all.Length];
            actual.Read(0, window, observed);
            return all.SequenceEqual(observed);
        }
        var order = new List<int>();
        int thread = Environment.CurrentManagedThreadId;
        var old = new TaskCompletionSource<RoomEdit>();
        int starts = 0;
        using var room = new RegionWorkQueue<int, RoomEdit, RoomEdit, RegionAsset>(
            (edit, _) => ++starts == 1 ? old.Task : Task.FromResult(edit),
            (key, edit) =>
            {
                var cells = new UiLightCell[4 * 4 * 4];
                for (int i = 0; i < cells.Length; ++i) cells[i] = Cell(4 * key + i % 4, i / 4 % 4, i / 16, edit);
                actual.Write(0, new(new(key * 4, 0, 0), new(4, 4, 4)), cells);
                order.Add(key);
                return new RegionAsset(Light(key, edit).ToString(), thread);
            });
        var state = new RoomEdit(1, false, 0, true);
        room.Request(1, state);
        room.Process();
        state = state with { Wall = 2 };
        room.Request(2, state, RegionPriority.Background);
        room.Request(0, state);
        room.Request(1, state);
        state = state with { DoorClosed = true };
        room.Request(1, state, RegionPriority.Occlusion);
        state = state with { LampRoom = 1 };
        room.Request(0, state);
        room.Request(1, state);
        state = state with { Power = false };
        room.Request(0, state);
        room.Request(1, state);
        room.Request(2, state, RegionPriority.Background);
        Check(room.WaitingCount == 3 && room.RunningCount == 1 && room.CoalescedCount == 6, "Nine edits coalesced into three snapshots");
        Check(room.Process(1) == 1 && order is [1] && room.Current(1)?.Name == "0", "Door occlusion first, even after lamp moves");
        Check(actual.Read(0, new UiCell3D(4, 0, 1)).Open == 0 && actual.Read(0, new UiCell3D(5, 0, 1)).Open == 1 &&
              actual.Read(0, new UiCell3D(1, 0, 1)).Open == 0, "Only the door region changes in the grid on the first frame");
        Check(room.Process(1) == 1 && order is [1, 0] && room.WaitingCount == 1, "Visible area before background");
        Check(room.Process(1) == 1 && order is [1, 0, 2], "Finish background within the third frame");
        old.SetResult(new(1, false, 0, true));
        Check(room.Process() == 0 && room.DiscardedCount == 1 && room.WaitingCount + room.RunningCount == 0 && SameAsFullRebuild(state) &&
              Enumerable.Range(0, 3).All(k => room.Current(k)?.Name == Light(k, state).ToString()), "Late light cannot undo final power off");
        state = state with { Power = true };
        foreach (int k in order.ToArray()) room.Request(k, state);
        Check(room.Process(3) == 3 && room.Current(0)?.Name == "0" && room.Current(1)?.Name == "4" && room.Current(2)?.Name == "0" &&
              SameAsFullRebuild(state),
            "A fresh relight matches a closed room with one colored wall");
        var detached = room.Visible(2)!;
        room.Request(2, state);
        room.Remove(2);
        Check(room.Current(2) == null && room.WaitingCount == 0 && detached.Releases == 1, "Removing a key drops pending work and retires its visible data");
        Console.WriteLine($"Region edits coalesced={room.CoalescedCount}, stale={room.DiscardedCount}, frames=3, pending={room.WaitingCount + room.RunningCount}");
    }
}
