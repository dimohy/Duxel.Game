using System.Numerics;
using Duxel.Core;

namespace Duxel.Game;

public readonly record struct Tile(SpriteRegion Region, UiColor Tint, bool Solid = false);
public readonly record struct CellRange(int Left, int Top, int Right, int Bottom)
{
    public int Count => (Right - Left) * (Bottom - Top);
}

/// <summary>A row-major map of palette indices. The outside of the map is solid for movement.</summary>
public sealed class TileMap
{
    private readonly ushort[] _cells;
    private readonly Tile[] _palette;
    public int Columns { get; }
    public int Rows { get; }
    public float CellSize { get; }
    public Vector2 Size => new(Columns * CellSize, Rows * CellSize);
    internal event Action<int, int>? Changed;

    public TileMap(int columns, int rows, float cellSize, ReadOnlySpan<Tile> palette)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(columns);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(rows);
        if (palette.Length is 0 or > 65536) throw new ArgumentOutOfRangeException(nameof(palette));
        if (cellSize <= 0 || !float.IsFinite(cellSize * Math.Max(columns, rows)))
            throw new ArgumentOutOfRangeException(nameof(cellSize));
        Columns = columns;
        Rows = rows;
        CellSize = cellSize;
        _palette = palette.ToArray();
        _cells = new ushort[checked(columns * rows)];
    }

    public bool Contains(int x, int y) => (uint)x < Columns && (uint)y < Rows;
    public bool Solid(int x, int y) => !Contains(x, y) || _palette[_cells[y * Columns + x]].Solid;
    public (int X, int Y) CellAt(Vector2 world) =>
        ((int)MathF.Floor(world.X / CellSize), (int)MathF.Floor(world.Y / CellSize));

    public int this[int x, int y]
    {
        get => Contains(x, y) ? _cells[y * Columns + x] : throw new ArgumentOutOfRangeException();
        set
        {
            if (!Contains(x, y) || (uint)value >= _palette.Length) throw new ArgumentOutOfRangeException(nameof(value));
            if (_cells[y * Columns + x] == value) return;
            _cells[y * Columns + x] = (ushort)value;
            Changed?.Invoke(x, y);
        }
    }

    public CellRange VisibleCells(UiRect world)
    {
        if (world.Width <= 0 || world.Height <= 0) return default;
        return new(
            (int)Math.Clamp(MathF.Floor(world.X / CellSize), 0, Columns),
            (int)Math.Clamp(MathF.Floor(world.Y / CellSize), 0, Rows),
            (int)Math.Clamp(MathF.Ceiling((world.X + world.Width) / CellSize), 0, Columns),
            (int)Math.Clamp(MathF.Ceiling((world.Y + world.Height) / CellSize), 0, Rows));
    }

    /// <summary>Cost depends on the visible range, even when the world contains millions of cells.</summary>
    public void Draw(SpriteBatch batch) => Draw(batch, VisibleCells(batch.VisibleWorld));

    internal void Draw(SpriteBatch batch, CellRange range)
    {
        for (int y = range.Top; y < range.Bottom; y++)
        for (int x = range.Left; x < range.Right; x++)
        {
            var tile = _palette[_cells[y * Columns + x]];
            if ((tile.Tint.Rgba >> 24) != 0)
                batch.Rect(tile.Region, new(x * CellSize, y * CellSize, CellSize, CellSize), tile.Tint);
        }
    }

    /// <summary>Slide an axis-aligned box along walls. The starting position must be free.</summary>
    public Vector2 Move(Vector2 center, Vector2 halfSize, Vector2 delta)
    {
        if (!float.IsFinite(center.X) || !float.IsFinite(center.Y) ||
            !float.IsFinite(delta.X) || !float.IsFinite(delta.Y) ||
            halfSize.X <= 0 || halfSize.Y <= 0 || !float.IsFinite(halfSize.X) || !float.IsFinite(halfSize.Y))
            throw new ArgumentOutOfRangeException(nameof(center));
        if (center.X < halfSize.X || center.Y < halfSize.Y ||
            center.X + halfSize.X > Size.X || center.Y + halfSize.Y > Size.Y)
            throw new ArgumentOutOfRangeException(nameof(center));
        // Sweep each crossed tile boundary, not just the destination. Use half-open
        // spans on the other axis so touching a wall does not block parallel motion.
        float Sweep(float p, float radius, float other, float extent, float distance, bool horizontal)
        {
            if (distance == 0) return p;
            int first = (int)MathF.Floor((other - extent) / CellSize);
            int last = (int)MathF.Ceiling((other + extent) / CellSize) - 1;
            int sign = Math.Sign(distance);
            float limit = horizontal ? Size.X : Size.Y;
            var target = Math.Clamp(p + distance, radius, limit - radius);
            int from = sign > 0 ? (int)MathF.Ceiling((p + radius) / CellSize)
                : (int)MathF.Floor((p - radius) / CellSize) - 1;
            int to = sign > 0 ? (int)MathF.Ceiling((target + radius) / CellSize) - 1
                : (int)MathF.Floor((target - radius) / CellSize);
            for (int cell = from; sign > 0 ? cell <= to : cell >= to; cell += sign)
            for (int i = first; i <= last; i++)
                if (horizontal ? Solid(cell, i) : Solid(i, cell))
                    return (sign > 0 ? cell : cell + 1) * CellSize - sign * radius;
            return target;
        }
        float x = Sweep(center.X, halfSize.X, center.Y, halfSize.Y, delta.X, true);
        float y = Sweep(center.Y, halfSize.Y, x, halfSize.X, delta.Y, false);
        return new(x, y);
    }
}
