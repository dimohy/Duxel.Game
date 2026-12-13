using System.Numerics;
using Duxel.Core;
using Duxel.Game;
using Duxel.Game.Content;
using Duxel.GameStudio;

internal static partial class Program
{
    private static void CityTests()
    {
        var doc = SceneYaml.Parse(SceneYaml.Write(StudioScenes.New("City")));
        var city = new CityGame(doc);
        city.ValidatePlay();
        var map = city.Map;
        Check(map.Connected == map.Developed && map is { Jobs: 64, Power: 72, Parks: 2, Capacity: 64, Population: 24 },
            "Initial city uses only services reachable from the square");
        Check(CityMap.Surface(new(8, 0)) == Ground.Water && map[new(8, 0)] == Building.Road,
            "Roads bridge the channel");
        Lot remote = new(-70, 21);
        Check(Lot.At(remote.Center) == remote && Lot.At(new Lot(-256, 255).Center) == new Lot(-256, 255),
            "Map screen conversion at negative and boundary cells");
        Check(!map.Build(new(256, 0), Building.Road, out _) && !map.Build(default, Building.Empty, out _)
            && !map.Build(new(8, 1), Building.Shop, out _) && !map.Build(new(0, 1), Building.Home, out _)
            && map.Cash == 440, "Reject outside, plaza demolition, flooded lot and occupied lot without charging");
        Check(map.Build(new(-6, 1), Building.Home, out _) && map.Housing == 144 && map.Cash == 410,
            "Building updates connected housing and the budget");
        Check(map.Build(new(-6, 0), Building.Empty, out _) && map.Housing == 132 && map.Cash == 412,
            "Demolition returns half a road and disconnects its neighbors");
        Check(map.Build(new(-6, 0), Building.Road, out _) && map.Housing == 144, "Rebuild reconnects service");
        int count = map.Developed;
        var visible = new List<Lot>();
        var testRect = new UiRect(0, 0, 960, 640);
        CityMap.Visible(testRect, visible);
        Check(visible.Count is > 600 and < 1000 && visible.Distinct().Count() == visible.Count
            && visible.SequenceEqual(visible.OrderBy(p => p.X + p.Y)), "Bounded, unique back-to-front tile traversal");
        var cells = visible.ToHashSet();
        int omissions = 0;
        for (int y = -256; y < 256; y++)
        for (int x = -256; x < 256; x++)
        {
            var lot = new Lot(x, y);
            var p = lot.Center;
            if (p.X >= -36 && p.X < 996 && p.Y >= -20 && p.Y < 740 && !cells.Contains(lot)) ++omissions;
        }
        Check(omissions == 0, "Compare visibility with a full 262,144-lot scan");
        CityMap.Visible(new(-30000, -30000, 10, 10), visible);
        Check(visible.Count == 0 && map.Developed == count, "Off-map view draws nothing without affecting development");
        using var session = new GameSession(new CityGame(doc));
        city = (CityGame)session.Simulation;
        city.SetCamera(new(new(30, 66, 960, 640), new(480, 320)));
        var tape = session.StartRecording();
        void Touch(Vector2 p, GameButtons buttons = GameButtons.Pointer) =>
            session.Advance(1d / 120, new(Pointer: p, Pressed: buttons, Inside: true));
        Touch(new(430, 554));
        Check(city.Tool == Building.Shop, "Choose a shop from the on-screen construction bar");
        Touch(new Lot(2, -1).Center);
        Touch(new Lot(3, -1).Center);
        Check(city.Map.Jobs == 116 && city.Map.Capacity == 72 && city.Map.Cash == 360, "New shops reveal the power constraint");
        Touch(new(610, 554));
        Touch(new Lot(2, 1).Center);
        Check(city.Map is { Power: 120, Capacity: 106, Cash: 325 }, "Solar field unlocks population growth");
        for (int i = 0; i < 3600 && !session.Finished; i++) session.Advance(1d / 30);
        Check(city.Won && city.Map.Population >= 100 && city.Map.Day == 10 && city.Map.Cash > 325, "Grow by tax days and reach 100 residents");
        var replay = new CityGame(doc);
        replay.SetCamera(city.Camera);
        session.Load(replay, tape);
        for (int i = 0; i < 18000 && !session.Finished; i++) session.Advance(1d / 144);
        Check(replay.Won && replay.Map.Cash == city.Map.Cash && replay.Map.Population == city.Map.Population,
            "Replaying city decisions reproduces the economy");
        var abandoned = new CityGame(doc);
        session.Load(abandoned);
        for (int i = 0; i < 2000 && !session.Finished; i++) session.Advance(.1);
        Check(abandoned.Lost && abandoned.Map.Day == 31 && abandoned.Map.Population == 64,
            "A city that cannot attract 100 residents by day 30 loses");
        var large = new CityGame(doc);
        large.SetCamera(new(new(0, 0, 960, 640), new(480, 320)));
        Draw(Context(), ui =>
        {
            if (!ui.IsPresentationPass) return;
            using var canvas = new StudioCanvas(ui);
            large.Draw(canvas, true);
            Check(large.VisibleLots < 1000 && large.VisibleCount > 600 && canvas.Batch.Batches <= 3,
                "Isometric landscape batches only visible lots");
        });
    }
}
