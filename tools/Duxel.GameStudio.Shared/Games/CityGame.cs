using System.Collections.Immutable;
using System.Numerics;
using Duxel.Core;
using Duxel.Game;
using Duxel.Game.Content;

namespace Duxel.GameStudio;

public static partial class StudioScenes
{
    private static SceneDocument City()
    {
        var nodes = ImmutableArray.CreateBuilder<SceneNode>();
        void Put(string kind, int x, int y, string? name = null)
        {
            Lot tile = new(x, y);
            nodes.Add(Prop(name ?? $"{kind} {nodes.Count + 1}", kind, tile.Center));
        }

        Put("Plaza", 0, 0, "Market square");
        Put("Tower", -1, -1, "North apartments");
        Put("Shop", -2, 1, "Saturday bakery");
        Put("Home", 1, -1, "Sunrise villa");
        Put("Home", -1, 1, "Cherry house");
        Put("Solar", -5, 1, "Solar field");
        Put("Park", 1, 1, "Fountain garden");
        Put("Tower", -4, -1, "Harbor lofts");
        Put("Home", -3, -1, "Hill house");
        Put("Shop", 1, 3, "The corner store");
        Put("Park", -1, -4, "Hilltop park");
        Put("Tower", 1, -3, "Clocktower flats");
        Put("Home", 3, 1, "Dune cottage");
        for (int i = -6; i <= 10; i++) if (i != 0) Put("Road", i, 0);
        for (int i = -5; i <= 6; i++) if (i != 0) Put("Road", 0, i);
        return new("Tidepool Bay", nodes.ToImmutable()) { Template = "City" };
    }
}

/// <summary>Grow a connected town in 30 days. Only development in the original document is persisted.</summary>
public sealed class CityGame : StudioGame
{
    internal static readonly string[] Palette = ["Home", "Road", "Shop", "Tower", "Solar", "Park", "Plaza", "Pine"];
    internal static bool IsBuilding(string kind) => kind is "Plaza" or "Home" or "Road" or "Shop" or "Tower" or "Solar" or "Park";
    internal static readonly Building[] Tools = [Building.Road, Building.Home, Building.Shop, Building.Tower, Building.Solar, Building.Park];
    private readonly Dictionary<Lot, int> _nodes = [];
    private readonly List<Lot> _visible = new(2048);
    private readonly List<int> _invalid = [];
    private readonly List<int> _extras = [];
    private Vector2 _focus = new(480, 320);
    private float _zoom = 1.18f;
    private int _selected;
    private string _message = "";
    private double _expire;
    internal Lot? Hover { get; private set; }
    public CityMap Map { get; } = new();
    public int VisibleLots => _visible.Count;
    public Building Tool => Tools[_selected];
    public override Vector2 CameraFocus => _focus;
    public override float PlayZoom => _zoom;
    public override string Objective => Lost ? "The city needs more residents" : Won ? "Tidepool thrives!"
        : $"Day {Map.Day}/30     Residents {Map.Population}/100";
    public override string Controls => "WASD   Pan    Wheel   Zoom    Click   Build    Right click   Clear";
    internal string Hint => Seconds < _expire ? _message :
        Map.Capacity >= 100 ? "Ready for new arrivals" :
        Map.Housing == Map.Capacity ? "Add homes or towers" :
        Map.Jobs == Map.Capacity ? "Build connected shops" :
        Map.Power == Map.Capacity ? "Install solar panels" : "Add a park by a road";

    public CityGame(SceneDocument doc) : base(doc)
    {
        for (int i = 0; i < Transforms.Length; i++)
        {
            var node = doc.Entities[i];
            if (!node.Visible) continue;
            if (!IsBuilding(node.Kind)) { _extras.Add(i); continue; }
            var lot = Lot.At(Transforms[i].Translation);
            if (!Map.Place(lot, Enum.Parse<Building>(node.Kind))) { _invalid.Add(i); continue; }
            _nodes.Add(lot, i);
        }
        Map.Reconnect();
        Map.Settle();
    }

    public override void ValidatePlay()
    {
        if (_invalid.Count != 0)
            throw new InvalidDataException("Move " + Document.Entities[_invalid[0]].Name + " to a free lot on land.");
        if (Map.Connected == 0) throw new InvalidDataException("The town needs a Plaza.");
    }

    public override int Pick(UiVector2 screen)
    {
        var world = Camera.ScreenToWorld(screen);
        var cell = Lot.At(new(world.X, world.Y));
        foreach (int i in _invalid)
            if (Lot.At(Transforms[i].Translation) == cell) return i;
        if (_nodes.TryGetValue(cell, out int node)) return node;
        return base.Pick(screen);
    }

    internal static UiRect ToolSlot(float width, float height, int index)
    {
        float pitch = MathF.Min(89, Math.Max(1, (width - 16) / Tools.Length));
        return new(width * .5f + (index - 3) * pitch + 2, height - 114, Math.Max(1, pitch - 4), 54);
    }

    public override bool Update(GameTick tick, GameInput input)
    {
        if (Won || Lost) return false;
        Seconds = (double)(tick.Index + 1) / tick.Rate;
        _zoom = Math.Clamp(_zoom * MathF.Pow(1.15f, input.Wheel), .55f, 2.4f);
        var target = _focus + input.Move * (tick.DeltaSeconds * 350 / _zoom);
        if (Lot.At(target).InBounds) _focus = target;
        if (input.WasPressed(GameButtons.Previous)) _selected = (_selected + Tools.Length - 1) % Tools.Length;
        if (input.WasPressed(GameButtons.Next)) _selected = (_selected + 1) % Tools.Length;
        var p = input.Pointer;
        var area = Camera.Viewport;
        Hover = null;
        if (input.Inside && p.Y >= 88 && p.Y < area.Height - 118)
        {
            var lot = Lot.At(WorldPointer(input));
            if (lot.InBounds) Hover = lot;
        }
        if (input.Inside && input.WasPressed(GameButtons.Pointer))
        {
            for (int i = 0; i < Tools.Length; ++i)
            {
                var slot = ToolSlot(area.Width, area.Height, i);
                if (p.X >= slot.X && p.X < slot.X + slot.Width && p.Y >= slot.Y && p.Y < slot.Y + slot.Height)
                    _selected = i;
            }
        }
        bool keyboard = input.WasPressed(GameButtons.Primary | GameButtons.Secondary);
        if ((Hover.HasValue && input.WasPressed(GameButtons.Pointer | GameButtons.AlternatePointer)) || keyboard)
        {
            var lot = keyboard ? Lot.At(_focus) : Hover!.Value;
            bool clear = input.WasPressed(GameButtons.Secondary | GameButtons.AlternatePointer);
            if (Map.Build(lot, clear ? Building.Empty : Tool, out _message))
            {
                _nodes.Remove(lot);
                Sound?.Invoke("Build", clear ? .65f : 1);
            }
            _expire = Seconds + 1.7;
        }
        if ((tick.Index + 1) % (tick.Rate * 6) == 0)
        {
            Map.NextDay();
            Won = Map.Population >= 100;
            Lost = !Won && (Map.Day > 30 || Map.Cash < 0);
            if (Won || Lost) Sound?.Invoke(Won ? "Win" : "Lose", 1);
        }
        return !Won && !Lost;
    }

    public override void Draw(StudioCanvas graphics, bool playing)
    {
        graphics.Begin(Camera);
        var visible = graphics.Batch.VisibleWorld;
        CityMap.Visible(visible, _visible);
        var atlas = graphics.Town;
        foreach (var lot in _visible) atlas.Land(graphics.Batch, lot, (float)Seconds);
        foreach (var lot in _visible)
        {
            var type = Map[lot];
            if (type == Building.Empty) continue;
            atlas.Floor(graphics.Batch, lot, type, Map.RoadMask(lot));
        }
        if (playing) atlas.Cursor(graphics.Batch, Hover ?? Lot.At(_focus));
        foreach (var lot in _visible)
        {
            var type = Map[lot];
            SceneNode? node = _nodes.TryGetValue(lot, out int i) ? Document.Entities[i] : null;
            if (node?.Texture != null) graphics.Prop(node, Transforms[i], Seconds);
            else atlas.Structure(graphics.Batch, lot, type, node?.Tint ?? StudioCanvas.White, Map.Online(lot), (float)Seconds);
        }
        foreach (int i in _extras) graphics.Prop(Document.Entities[i], Transforms[i], Seconds);
        foreach (int i in _invalid) atlas.Cursor(graphics.Batch, Lot.At(Transforms[i].Translation), true);
        VisibleCount = graphics.End();
        DrawAtmosphere(graphics);
        if (playing) graphics.CityHud(this);
    }
}
