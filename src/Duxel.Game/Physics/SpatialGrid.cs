using Duxel.Core;

namespace Duxel.Game;

/// <summary>Uniform grid for integer object IDs. Query returns each intersecting ID once.
/// Touching edges intersect. The owner can update individual entries or rebuild without allocating per cell.</summary>
public sealed class SpatialGrid
{
    private readonly Dictionary<(int X, int Y), List<int>> _cells = new();
    private readonly Dictionary<int, UiRect> _bounds = new();
    private readonly Stack<List<int>> _free = new();
    private readonly HashSet<int> _seen = new();
    public float CellSize { get; }
    public int Count => _bounds.Count;
    public int OccupiedCells => _cells.Count;
    public int LastCandidates { get; private set; }

    public SpatialGrid(float cellSize)
    {
        if (!float.IsFinite(cellSize) || cellSize <= 0) throw new ArgumentOutOfRangeException(nameof(cellSize));
        CellSize = cellSize;
    }

    private CellRange Range(UiRect area)
    {
        if (area.Width < 0 || area.Height < 0) throw new ArgumentOutOfRangeException(nameof(area));
        int Cell(float value)
        {
            float index = MathF.Floor(value / CellSize);
            if (!(index >= -1_000_000_000 && index <= 1_000_000_000)) throw new ArgumentOutOfRangeException(nameof(area));
            return (int)index;
        }
        int left = Cell(area.X), top = Cell(area.Y);
        int right = Cell(area.X + area.Width) + 1, bottom = Cell(area.Y + area.Height) + 1;
        if ((long)(right - left) * (bottom - top) > 1_048_576)
            throw new ArgumentOutOfRangeException(nameof(area), "Choose a coarser grid for this area.");
        return new(left, top, right, bottom);
    }

    public void Set(int id, UiRect area)
    {
        var next = Range(area);
        if (_bounds.TryGetValue(id, out var old))
        {
            if (Range(old) == next) { _bounds[id] = area; return; }
            Remove(id);
        }
        _bounds.Add(id, area);
        for (int y = next.Top; y < next.Bottom; y++)
        for (int x = next.Left; x < next.Right; x++)
        {
            if (!_cells.TryGetValue((x, y), out var ids))
                _cells.Add((x, y), ids = _free.TryPop(out var spare) ? spare : new());
            ids.Add(id);
        }
    }

    public bool Remove(int id)
    {
        if (!_bounds.Remove(id, out var area)) return false;
        var range = Range(area);
        for (int y = range.Top; y < range.Bottom; y++)
        for (int x = range.Left; x < range.Right; x++)
        {
            var ids = _cells[(x, y)];
            ids.Remove(id);
            if (ids.Count != 0) continue;
            _cells.Remove((x, y));
            _free.Push(ids);
        }
        return true;
    }

    public void Clear()
    {
        foreach (var ids in _cells.Values) { ids.Clear(); _free.Push(ids); }
        _cells.Clear();
        _bounds.Clear();
        _seen.Clear();
        LastCandidates = 0;
    }

    /// <summary>Replaces the contents of results. Order follows cell traversal and insertion.</summary>
    public void Query(UiRect area, List<int> results)
    {
        ArgumentNullException.ThrowIfNull(results);
        var range = Range(area);
        results.Clear();
        _seen.Clear();
        for (int y = range.Top; y < range.Bottom; y++)
        for (int x = range.Left; x < range.Right; x++)
        {
            if (!_cells.TryGetValue((x, y), out var ids)) continue;
            foreach (int id in ids)
            {
                if (!_seen.Add(id)) continue;
                var b = _bounds[id];
                if (b.X > area.X + area.Width || b.Y > area.Y + area.Height ||
                    b.X + b.Width < area.X || b.Y + b.Height < area.Y) continue;
                results.Add(id);
            }
        }
        LastCandidates = _seen.Count;
    }
}
