using System.Numerics;
using Duxel.Core;
using Duxel.Game;
using Duxel.Game.Content;

namespace Duxel.GameStudio;

/// <summary>Context-owned artwork shared between edit and play views.</summary>
public sealed partial class StudioCanvas : IDisposable
{
    public UiImmediateContext Ui { get; }
    public UiDrawListBuilder Draw => Ui.GetWindowDrawList();
    public SpriteBatch Batch { get; } = new();
    public TextureStore Images { get; }
    internal GroveAtlas Art { get; }
    private readonly Dictionary<string, SpriteRegion> _files = new(StringComparer.Ordinal);
    internal static readonly UiColor White = new(255, 255, 255);

    public StudioCanvas(UiImmediateContext ui)
    {
        Ui = ui;
        Images = new(ui);
        Art = new(Images);
    }

    // Reopening a scene must see updated files, even when their paths haven't changed.
    // Keep the generated atlases and reuse file uploads for ordinary document edits.
    internal void UnloadFiles()
    {
        foreach (var name in _files.Keys) Images.Unload(Path.GetFullPath(name, _folder!));
        _files.Clear();
        foreach (var asset in _models.Values)
            foreach (var id in asset.Keys) Images.Unload(id);
        _models.Clear();
        _poses.Clear();
        _folder = null;
    }

    public void LoadImages(SceneDocument document, string folder)
    {
        var incoming = new Dictionary<string, SpriteRegion>(StringComparer.Ordinal);
        try
        {
            foreach (var node in document.Entities)
            {
                if (node.Texture is not { } path || incoming.ContainsKey(path)) continue;
                var file = Path.GetFullPath(path, folder);
                incoming.Add(path, new(Images.Load(file).TextureId));
            }
            LoadModels(document, folder);
        }
        catch
        {
            foreach (var pair in incoming)
                if (!_files.ContainsValue(pair.Value)) Images.Unload(Path.GetFullPath(pair.Key, folder));
            throw;
        }
        foreach (var pair in _files)
            if (!incoming.ContainsValue(pair.Value)) Images.Unload(Path.GetFullPath(pair.Key, _folder!));
        _files.Clear();
        foreach (var pair in incoming) _files.Add(pair.Key, pair.Value);
        _folder = folder;
    }

    private string? _folder;
    public void Begin(UiCamera2D camera) => Batch.Begin(Draw, camera);

    public int End()
    {
        Batch.End();
        return Batch.Submitted;
    }

    public void Grid(UiCamera2D camera, float pitch)
    {
        if (!float.IsFinite(pitch) || pitch <= 0) throw new ArgumentOutOfRangeException(nameof(pitch));
        Batch.Flush();
        var clip = Batch.VisibleWorld;
        while (pitch * camera.Zoom < 12) pitch *= 2;
        // Count lines in the visible rectangle. At large world coordinates a float
        // step smaller than one ULP would never advance a world-space loop.
        float left = MathF.Floor(clip.X / pitch) * pitch, top = MathF.Floor(clip.Y / pitch) * pitch;
        for (int i = 0; i <= clip.Width / pitch + 1; i++)
        {
            float x = left + i * pitch;
            Draw.AddLine(camera.WorldToScreen(new(x, clip.Y)), camera.WorldToScreen(new(x, clip.Y + clip.Height)),
                new UiColor(117, 149, 183, 44));
        }
        for (int i = 0; i <= clip.Height / pitch + 1; i++)
        {
            float y = top + i * pitch;
            Draw.AddLine(camera.WorldToScreen(new(clip.X, y)), camera.WorldToScreen(new(clip.X + clip.Width, y)),
                new UiColor(117, 149, 183, 44));
        }
    }

    public void Prop(SceneNode node, Matrix3x2 world, double seconds, bool moving = false, bool left = false)
    {
        var size = node.Size;
        bool custom = node.Texture != null;
        var frame = custom ? _files.GetValueOrDefault(node.Texture!, Art.Solid) :
            moving ? Art.Walk.Sample(seconds) : Art.Get(node.Kind);
        if (!custom && node.Kind != "Spark")
        {
            var shadow = world;
            shadow.M32 += size.Y * world.M22 * .35f;
            Batch.Draw(Art[11], new(size.X * .95f, size.Y * .42f), shadow, White);
        }
        if (!custom && node.Kind is "Spark" or "Beacon")
        {
            float pulse = (float)Math.Sin(seconds * 4 + world.M31);
            world.M32 += 2 * pulse;
            Batch.Draw(Art[12], size * (3.5f + .28f * pulse), world, White);
        }
        if (left) frame = frame with { Min = new(frame.Max.X, frame.Min.Y), Max = new(frame.Min.X, frame.Max.Y) };
        Batch.Draw(frame, size, world, node.Tint);
    }

    public void Fill(float x, float y, float width, float height, UiColor color) =>
        Batch.Rect(Art.Solid, new(x, y, width, height), color);

    private static int Noise(int x, int y)
    {
        uint n = unchecked((uint)(x * 982451653 ^ y * 961748941));
        n = (n ^ (n >> 16)) * 0x7feb352dU;
        return (int)((n ^ (n >> 15)) & 0x7fffffff);
    }

    private TileLayer? _terrain;

    internal int GroveGround(TileMap map, UiCamera2D camera)
    {
        // Every Grove adventure builds the same constant map. Keep the first one, so that a new
        // preview after each edit does not repaint and upload the whole terrain again.
        _terrain ??= new(Ui, map, 16, PaintGround);
        return _terrain.Draw(camera);
    }

    private void PaintGround(SpriteBatch batch, TileMap map, CellRange range)
    {
        void Fill(float x, float y, float width, float height, UiColor color) =>
            batch.Rect(Art.Solid, new(x, y, width, height), color);

        var bridge = Art[16].Cell(1, 1, 0);
        // The bridge cell is inset past its transparent gutter so adjacent boards meet.
        bridge = new(bridge.Texture, new(bridge.Min.X + 4.5f / 448, bridge.Min.Y + 4.5f / 224),
            new(bridge.Max.X - 4.5f / 448, bridge.Max.Y - 4.5f / 224));
        for (int y = range.Top; y < range.Bottom; y++)
        for (int x = range.Left; x < range.Right; x++)
        {
            int seed = Noise(x, y), type = map[x, y];
            int px = 32 * x, py = 32 * y;
            byte value = (byte)(seed % 9);
            if (type == 1 || type == 2)
            {
                Fill(px, py, 32, 32, new(35, (byte)(122 + value), (byte)(158 + value)));
                if (type == 2)
                {
                    batch.Rect(bridge, new(px, py, 32, 32), White);
                    if (map[x, y - 1] != 2)
                    {
                        Fill(px, py, 32, 3, new(91, 46, 48)); Fill(px, py - 3, 32, 4, new(255, 181, 92));
                    }
                }
                else
                {
                    if (map[x - 1, y] is 0 or 3) Fill(px, py, 5, 32, new(123, 216, 183));
                    if (map[x + 1, y] is 0 or 3) Fill(px + 27, py, 5, 32, new(123, 216, 183));
                }
                continue;
            }
            bool trail = type == 3;
            var ground = trail ? new UiColor((byte)(219 + value), (byte)(167 + value), 101)
                : new UiColor((byte)(76 + value), (byte)(148 + value), 91);
            Fill(px, py, 32, 32, ground);
            for (int i = 0; i < 3; i++)
            {
                int s = seed >> (i * 6);
                Fill(px + s % 24, py + (s >> 7) % 28, 3 + s % 5, 2, trail
                    ? new(157, 103, 84, 97) : new(38, 99, 69, 90));
            }
            if (trail)
            {
                for (int i = 0; i < 4; i++)
                {
                    int dx = i == 0 ? -1 : i == 1 ? 1 : 0, dy = i == 2 ? -1 : i == 3 ? 1 : 0;
                    if (!map.Contains(x + dx, y + dy) || map[x + dx, y + dy] != 0) continue;
                    for (int k = 0; k < 4; k++)
                    {
                        int edge = (seed >> k * 2) % 7 + 4;
                        Fill(px + (dx == 0 ? k * 8 : dx < 0 ? 0 : 32 - edge),
                            py + (dy == 0 ? k * 8 : dy < 0 ? 0 : 32 - edge),
                            dx == 0 ? 8 : edge, dy == 0 ? 8 : edge, new(92, 155, 88));
                    }
                }
            }
            else if (seed % 3 == 0)
                batch.Rect(Art[13 + (seed >> 4) % 3], new(px, py, 22, 22), White);
        }
    }

    internal void GroveDetails(TileMap map, float time)
    {
        var v = Batch.VisibleWorld;
        var range = map.VisibleCells(new(v.X - 64, v.Y - 64, v.Width + 128, v.Height + 128));
        for (int y = range.Top; y < range.Bottom; y++)
        for (int x = range.Left; x < range.Right; x++)
        {
            if (map[x, y] != 1) continue;
            int seed = Noise(x, y);
            float ripple = MathF.Sin(time * 1.7f + seed % 46);
            Fill(32 * x + 8 + ripple * 3, 32 * y + 9 + seed % 12, 7 + seed % 8, 2, new(112, 221, 207, 160));
        }

        for (int y = range.Top; y < range.Bottom; y++)
        for (int x = range.Left; x < range.Right; x++)
        {
            if (map[x, y] != 0) continue;
            int seed = Noise(x, y);
            if (x is 0 or 29 || y is 0 or 19 || ((x is 1 or 28 || y is 1 or 18) && seed % 3 == 0))
            {
                int s = 66 + seed % 26;
                Batch.Rect(Art[seed % 7 == 3 ? 5 : 4],
                    new(32 * x + 16 - s / 2, 32 * y - s / 2 + 12, s, s + 10), new(189, 226, 215));
            }
        }
    }

    public void Dispose()
    {
        _terrain?.Dispose();
        Images.Dispose();
    }
}
