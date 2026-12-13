using System.Numerics;
using Duxel.Core;

namespace Duxel.GameStudio;

public enum Building : byte { Empty, Road, Home, Shop, Park, Tower, Solar, Plaza }
public enum Ground : byte { Grass, Pine, Grove, Beach, Water }
public readonly record struct Lot(int X, int Y)
{
    public bool InBounds => X is >= -256 and < 256 && Y is >= -256 and < 256;
    public Vector2 Center => new(480 + (X - Y) * 32, 320 + (X + Y) * 16);
    public Lot Neighbor(int direction) => direction switch
    {
        0 => new(X + 1, Y), 1 => new(X, Y + 1), 2 => new(X - 1, Y), 3 => new(X, Y - 1),
        _ => throw new ArgumentOutOfRangeException(nameof(direction))
    };

    public static Lot At(Vector2 position)
    {
        float u = (position.X - 480) / 64, v = (position.Y - 320) / 32;
        return new((int)MathF.Floor(v + u + .5f), (int)MathF.Floor(v - u + .5f));
    }
}

/// <summary>Dense immutable terrain, sparse development. Rebuild connectivity after construction,
/// never for a camera move or an economy tick.</summary>
public sealed class CityMap
{
    public const int Width = 512;
    private static readonly Ground[] Terrain = CreateTerrain();
    private readonly Dictionary<Lot, Building> _buildings = new();
    private readonly HashSet<Lot> _connected = new();
    private readonly Queue<Lot> _network = new();
    public int Developed => _buildings.Count;
    public int Connected => _connected.Count;
    public int Capacity { get; private set; }
    public int Housing { get; private set; }
    public int Jobs { get; private set; }
    public int Power { get; private set; }
    public int Parks { get; private set; }
    public int Population { get; private set; }
    public int Cash { get; private set; } = 440;
    public int Day { get; private set; } = 1;
    public int NetIncome => 8 + Population / 3 + Math.Min(Jobs, Population) / 4 - _buildings.Count / 3 - Parks;
    public Building this[Lot lot] => _buildings.GetValueOrDefault(lot);
    public bool Online(Lot lot) => _connected.Contains(lot);
    public static Ground Surface(Lot cell) => cell.InBounds
        ? Terrain[(cell.Y + 256) * Width + cell.X + 256] : Ground.Water;

    internal static int Noise(Lot cell)
    {
        uint bits = unchecked((uint)(cell.X * 73856093 ^ cell.Y * 19349663));
        bits = (bits ^ (bits >> 13)) * 0x7feb352d;
        return (int)((bits ^ (bits >> 17)) & int.MaxValue);
    }

    private static Ground[] CreateTerrain()
    {
        var result = new Ground[Width * Width];
        for (int y = -256; y < 256; y++)
        {
            int river = (int)MathF.Round(2 * MathF.Sin(y * .17f) + MathF.Sin(y * .043f) * 5);
            for (int x = -256; x < 256; x++)
            {
                int shore = ((x - river - 7 + 288) % 48 + 48) % 48;
                int seed = Noise(new(x, y)) % 20;
                result[(y + 256) * Width + x + 256] = shore switch
                {
                    0 or 1 or 2 or 3 => Ground.Water,
                    4 or 47 => Ground.Beach,
                    _ => seed < 4 ? Ground.Pine : seed < 7 ? Ground.Grove : Ground.Grass
                };
            }
        }
        return result;
    }

    public static int Price(Building kind) => kind switch
    {
        Building.Road => 5, Building.Home => 30, Building.Shop => 40, Building.Park => 18,
        Building.Tower => 72, Building.Solar => 35, Building.Empty => 0,
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    internal bool Place(Lot lot, Building type)
    {
        if (!lot.InBounds || (Surface(lot) == Ground.Water && type != Building.Road)) return false;
        return _buildings.TryAdd(lot, type);
    }

    public bool Build(Lot lot, Building type, out string message)
    {
        if (!lot.InBounds) { message = "Outside the map"; return false; }
        if (type == Building.Empty)
        {
            var previous = this[lot];
            if (previous is Building.Empty or Building.Plaza) { message = "Choose a building or road"; return false; }
            Cash += Price(previous) / 2;
            _buildings.Remove(lot);
            Reconnect();
            message = "Demolished · half cost returned";
            return true;
        }
        if (this[lot] != Building.Empty) { message = "Lot occupied"; return false; }
        int price = Price(type);
        if (Cash < price) { message = "Wait for tax income"; return false; }
        if (!Place(lot, type)) { message = "Only roads cross water"; return false; }
        Cash -= price;
        Reconnect();
        message = Online(lot) ? "Connected to the plaza" : "Connect a road to the plaza";
        return true;
    }

    public int RoadMask(Lot cell)
    {
        int mask = 0;
        for (int i = 0; i < 4; i++)
            if (this[cell.Neighbor(i)] is Building.Road or Building.Plaza) mask |= 1 << i;
        return mask;
    }

    internal void Reconnect()
    {
        _connected.Clear();
        _network.Clear();
        foreach (var (lot, type) in _buildings)
            if (type == Building.Plaza)
            {
                _connected.Add(lot);
                _network.Enqueue(lot);
            }
        Housing = Parks = 0;
        Jobs = 12;
        Power = 24;
        while (_network.TryDequeue(out var road))
        {
            for (int i = 0; i < 4; i++)
            {
                var cell = road.Neighbor(i);
                var type = this[cell];
                if (type == Building.Empty || !_connected.Add(cell)) continue;
                switch (type)
                {
                    case Building.Road: _network.Enqueue(cell); break;
                    case Building.Home: Housing += 12; break;
                    case Building.Tower: Housing += 28; break;
                    case Building.Shop: Jobs += 26; break;
                    case Building.Park: Parks++; break;
                    case Building.Solar: Power += 48; break;
                }
            }
        }
        Capacity = Math.Min(Math.Min(Housing, Jobs), Math.Min(Power, 30 + Parks * 38));
    }

    public void NextDay()
    {
        Day++;
        Population += Math.Clamp(Capacity - Population, -7, 9);
        Cash += NetIncome;
    }

    internal void Settle() => Population = Math.Min(24, Capacity);

    /// <summary>Visit only visible diagonals. Order runs from the far shore towards the viewer.</summary>
    public static void Visible(UiRect world, List<Lot> results)
    {
        results.Clear();
        if (world.Width <= 0 || world.Height <= 0) return;
        int first = (int)Math.Clamp(MathF.Floor((world.Y - 320 - 20) / 16), -512, 511);
        int last = (int)Math.Clamp(MathF.Ceiling((world.Y + world.Height - 320 + 100) / 16), -513, 510);
        int left = (int)Math.Clamp(MathF.Floor((world.X - 480 - 36) / 32), -511, 512);
        int right = (int)Math.Clamp(MathF.Ceiling((world.X + world.Width - 480 + 36) / 32), -512, 511);
        for (int sum = first; sum <= last; sum++)
        for (int diff = left + ((left ^ sum) & 1); diff <= right; diff += 2)
        {
            Lot lot = new((sum + diff) / 2, (sum - diff) / 2);
            if (lot.InBounds) results.Add(lot);
        }
    }
}
