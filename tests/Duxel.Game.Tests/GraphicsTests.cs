using System.Numerics;
using Duxel.Core;
using Duxel.Game;

internal static partial class Program
{
    private static void GraphicsTests()
    {
        var atlas = new SpriteRegion(new(9));
        var frames = Enumerable.Range(0, 4).Select(i => atlas.Cell(2, 2, i)).ToArray();
        Check(frames[3].Min == new UiVector2(.5f, .5f) && frames[3].Max == new UiVector2(1, 1), "atlas cells");
        Throws<ArgumentOutOfRangeException>(() => atlas.Cell(2, 2, 4), "out-of-range atlas cell");
        var clip = new SpriteAnimation(frames, 2, AnimationMode.PingPong);
        Check(Enumerable.Range(0, 8).Select(i => clip.FrameIndex(i * .5)).SequenceEqual([0, 1, 2, 3, 2, 1, 0, 1]),
            "ping-pong has no duplicated endpoints");
        Check(new SpriteAnimation(frames, 2, AnimationMode.Once).Sample(20) == frames[3] &&
            new SpriteAnimation(frames, 2).Sample(2) == frames[0], "once and loop clips");
        var white = new UiColor(255, 255, 255);
        var map = new TileMap(12, 8, 10, [new(atlas, white), new(atlas, white, true)]);
        for (int y = 0; y < map.Rows; y++) map[4, y] = 1;
        Check(map.VisibleCells(new(10, 20, 10, 10)).Count == 1 && map.VisibleCells(new(-9, -9, 10, 10)).Count == 1 &&
              map.VisibleCells(new(140, 0, 30, 90)).Count == 0, "tile visibility uses half-open bounds");
        Check(map.Move(new(10, 10), new(4), new(1000, 27)) == new Vector2(36, 37) &&
            map.Move(new(91, 30), new(4), new(-100, -50)) == new Vector2(54, 4), "sweep blocks tunneling and slides both ways");
        Check(map.Move(new(36, 37), new(4), new(2, 6)) == new Vector2(36, 43), "slide at exact tile edge");
        Check(map.CellAt(new(-1, -1)) == (-1, -1) && map.Solid(-1, 0), "negative coordinates do not wrap");
        Throws<ArgumentOutOfRangeException>(() => map[1, 1] = 2, "bad palette index");
        using var context = Context();
        var batch = new SpriteBatch(4);
        using var frame = Draw(context, ui =>
        {
            if (!ui.IsPresentationPass) return;
            var list = ui.GetWindowDrawList();
            var previous = list.GetClipRect();
            var camera = new UiCamera2D(new(0, 0, 40, 20), new(20, 10));
            batch.Begin(list, camera);
            map.Draw(batch);
            batch.Draw(atlas, new(8), new Transform2D(new(20, 12), MathF.PI / 4, Vector2.One), white);
            batch.Rect(atlas, new(100, 100, 5, 5), white);
            batch.End();
            Check(batch.Submitted == 9 && batch.Batches == 3 && batch.Culled == 1 && list.GetClipRect() == previous,
                "ordered sprite batches, rotation, culling and clip restoration");
        });
        Check(frame.TotalVertexCount >= 36 && frame.TotalIndexCount >= 54, "sprites produced textured quads");

        TextureStore? assets = null;
        UiTextureId id = default;
        using var created = Draw(context, ui =>
        {
            if (!ui.IsPresentationPass) return;
            assets = new(ui);
            id = assets.Add("sky", new(1, 1, [100, 230, 210, 255])).TextureId;
            Check(assets.ResidentPixelBytes == 4, "texture storage accounting");
            Throws<ArgumentException>(() => assets.Add("sky", default), "duplicate texture is rejected");
        });
        Check(created.TextureUpdates.Any(x => x.Kind == UiTextureUpdateKind.Create && x.TextureId == id), "texture upload queued");
        using var released = Draw(context, ui =>
        {
            if (!ui.IsPresentationPass) return;
            assets!.Dispose();
            assets.Dispose();
            Check(assets.ResidentPixelBytes == 0, "texture cache released");
        });
        Check(released.TextureUpdates.Count(x => x.Kind == UiTextureUpdateKind.Destroy && x.TextureId == id) == 1,
            "release queues exactly one texture destruction");
    }
}
