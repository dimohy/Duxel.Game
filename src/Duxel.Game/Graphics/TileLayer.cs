using Duxel.Core;

namespace Duxel.Game;

/// <summary>Retains visible terrain chunks in world coordinates. Draw moving objects afterwards.
/// A custom painter must draw only the supplied cells and may inspect their immediate neighbors.</summary>
public sealed class TileLayer : IDisposable
{
    private sealed class Chunk(string id)
    {
        internal readonly string Id = id;
        internal long Revision;
        internal int Sprites;
        internal bool Visible;
    }

    private static long _sequence;
    private readonly long _id = Interlocked.Increment(ref _sequence);
    private readonly UiImmediateContext _ui;
    private readonly int _size;
    private readonly Action<SpriteBatch, TileMap, CellRange>? _paint;
    private readonly Dictionary<(int X, int Y), Chunk> _chunks = [];
    private readonly List<(int X, int Y)> _retired = [];
    private readonly SpriteBatch _batch = new();
    private bool _disposed;

    public TileMap Map { get; }
    public int Rebuilt { get; private set; }
    public int Reused { get; private set; }
    public int ResidentChunks => _chunks.Count;

    public TileLayer(UiImmediateContext ui, TileMap map, int chunkSize = 16,
        Action<SpriteBatch, TileMap, CellRange>? paint = null)
    {
        ArgumentNullException.ThrowIfNull(ui);
        ArgumentNullException.ThrowIfNull(map);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(chunkSize);
        _ui = ui;
        Map = map;
        _size = chunkSize;
        _paint = paint;
        map.Changed += InvalidateCell;
    }

    private void InvalidateCell(int x, int y)
    {
        // A changed border can affect a neighboring road, shoreline or autotile.
        int border = _paint == null ? 0 : 1;
        for (int row = Math.Max(y - border, 0) / _size; row <= (y + border) / _size; row++)
        for (int column = Math.Max(x - border, 0) / _size; column <= (x + border) / _size; column++)
            if (_chunks.TryGetValue((column, row), out var chunk)) chunk.Revision++;
    }

    /// <summary>Repaint the visible chunks after changing a palette or a painter setting.</summary>
    public void Invalidate()
    {
        foreach (var chunk in _chunks.Values) chunk.Revision++;
    }

    /// <returns>The number of sprites submitted in visible chunks, including cached ones.</returns>
    public int Draw(UiCamera2D camera)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Rebuilt = Reused = 0;
        if (!_ui.IsPresentationPass) return 0;
        var clip = _ui.GetWindowDrawList().GetClipRect();
        int submitted = 0;
        if (camera.TryCreateLayer(clip, out var layer))
        {
            var cells = Map.VisibleCells(camera.GetVisibleWorld(clip));
            if (cells.Count > 0)
            {
                for (int row = cells.Top / _size; row * (long)_size < cells.Bottom; row++)
                for (int column = cells.Left / _size; column * (long)_size < cells.Right; column++)
                    submitted += DrawChunk(column, row, layer);
            }
        }
        // Bound the cache by the visible area, even when traversing a very large map.
        foreach (var (key, chunk) in _chunks)
        {
            if (!chunk.Visible) _retired.Add(key);
            chunk.Visible = false;
        }
        foreach (var key in _retired)
        {
            _ui.RemoveLayer(_chunks[key].Id);
            _chunks.Remove(key);
        }
        _retired.Clear();
        return submitted;
    }

    private int DrawChunk(int column, int row, UiLayer3D layer)
    {
        if (!_chunks.TryGetValue((column, row), out var chunk))
        {
            chunk = new($"tile/{_id}/{column}/{row}");
            _chunks.Add((column, row), chunk);
        }
        chunk.Visible = true;
        var options = new UiLayerOptions(false, 1, default)
        {
            Scene3D = layer, ContentVersion = chunk.Revision, FontAtlasIndependent = true
        };
        if (_ui.TryReplayLayer(chunk.Id, options))
        {
            Reused++;
            return chunk.Sprites;
        }

        bool build = _ui.BeginLayer(chunk.Id, options);
        try
        {
            if (build)
            {
                int left = column * _size, top = row * _size;
                var range = new CellRange(left, top, left + Math.Min(_size, Map.Columns - left),
                    top + Math.Min(_size, Map.Rows - top));
                var world = Map.Size;
                _batch.Begin(_ui.GetWindowDrawList(), new(new(0, 0, world.X, world.Y), new(world.X * .5f, world.Y * .5f)));
                try
                {
                    if (_paint == null) Map.Draw(_batch, range);
                    else _paint(_batch, Map, range);
                }
                finally { _batch.End(); }
                chunk.Sprites = _batch.Submitted;
                Rebuilt++;
            }
        }
        finally { _ui.EndLayer(); }
        return chunk.Sprites;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Map.Changed -= InvalidateCell;
        foreach (var chunk in _chunks.Values) _ui.RemoveLayer(chunk.Id);
        _chunks.Clear();
    }
}
