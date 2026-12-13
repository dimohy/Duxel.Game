using System.Numerics;
using Duxel.Core;
using Duxel.Game;

namespace Duxel.GameStudio;

internal sealed partial class TownAtlas
{
    private static int BuildingFrame(Building type) => type switch
    {
        Building.Home => Home, Building.Park => Park, Building.Shop => Shop, Building.Plaza => Plaza,
        Building.Tower => Tower, Building.Solar => Solar, Building.Road => Road + 15,
        _ => throw new ArgumentOutOfRangeException(nameof(type))
    };

    internal void Thumbnail(UiDrawListBuilder draw, Building kind, UiRect bounds)
    {
        var sprite = Frame(BuildingFrame(kind));
        int cut = kind is Building.Plaza or Building.Tower ? 0 : kind == Building.Road ? 55 : 44;
        float scale = Math.Min(bounds.Width / W, bounds.Height / (H - cut));
        float x = bounds.X + (bounds.Width - W * scale) * .5f;
        float y = bounds.Y + (bounds.Height - (H - cut) * scale) * .5f;
        draw.AddImage(sprite.Texture, new(x, y), new(x + W * scale, y + (H - cut) * scale),
            new(sprite.Min.X, sprite.Min.Y + cut / (float)(H * R)), sprite.Max, StudioCanvas.White);
    }

    private void Draw(SpriteBatch batch, int tile, Vector2 p, UiColor tint, int cut = 0)
    {
        var sprite = Frame(tile);
        sprite = sprite with { Min = new(sprite.Min.X, sprite.Min.Y + cut / (float)(H * R)) };
        batch.Rect(sprite, new(p.X - W / 2, p.Y - GroundY + cut, W, H - cut), tint);
    }

    internal void Land(SpriteBatch batch, Lot lot, float time)
    {
        int seed = CityMap.Noise(lot);
        int tile = CityMap.Surface(lot) switch
        {
            Ground.Water => Water + ((seed + (int)(time * 2)) & 3),
            Ground.Beach => Sand,
            _ => Lawn + (seed & 3)
        };
        Draw(batch, tile, lot.Center, StudioCanvas.White, 78);
    }

    internal void Cursor(SpriteBatch batch, Lot lot, bool invalid = false) =>
        Draw(batch, Select, lot.Center, invalid ? new(255, 88, 80) : StudioCanvas.White, 78);

    internal void Floor(SpriteBatch batch, Lot lot, Building type, int mask) =>
        Draw(batch, type == Building.Road ? Road + mask : Plain, lot.Center, StudioCanvas.White, 78);

    internal void Structure(SpriteBatch batch, Lot lot, Building type, UiColor tint, bool online, float time)
    {
        int seed = CityMap.Noise(lot);
        if (type == Building.Empty)
        {
            switch (CityMap.Surface(lot))
            {
                case Ground.Pine: Draw(batch, Pine, lot.Center, tint, 53); break;
                case Ground.Grove: Draw(batch, Grove, lot.Center, tint, 53); break;
                case Ground.Water when seed % 31 == 1:
                    Draw(batch, Ferry, lot.Center + new Vector2(3 * MathF.Sin(time + seed % 30), MathF.Cos(time * 2)), tint, 73);
                    break;
            }
            return;
        }
        if (type == Building.Road)
        {
            if (lot.X == 0 && lot.Y is > -5 and < 6 && ((lot.Y + (int)time) % 5 == 0))
            {
                float progress = .5f - time % 1;
                Draw(batch, Taxi, lot.Center + new Vector2(-32, 16) * progress, tint, 78);
            }
        }
        else
        {
            int tile = type == Building.Home && seed % 2 == 0 ? Roof : BuildingFrame(type);
            Draw(batch, tile, lot.Center, tint, type is Building.Tower or Building.Plaza ? 0 : 46);
        }
        if (!online) Draw(batch, Offline, lot.Center - new Vector2(0, type == Building.Road ? 8 : 38), tint, 84);
    }
}

public sealed partial class StudioCanvas
{
    private TownAtlas? _town;
    internal TownAtlas Town => _town ??= new(Images);

    internal void CityHud(CityGame city)
    {
        var viewport = city.Camera.Viewport;
        var map = city.Map;
        float w = viewport.Width, h = viewport.Height;
        if (w < 280 || h < 222) return;
        UiColor dark = new(14, 36, 53, 235), light = new(242, 248, 247), yellow = new(255, 222, 130),
            mint = new(122, 242, 203);
        void Text(UiRect rect, string label, UiColor color, float size = 13) =>
            Ui.DrawTextAligned(rect, label, color, UiItemHorizontalAlign.Center, UiItemVerticalAlign.Center, size);
        void Panel(UiRect rect, UiColor color) =>
            Draw.AddRectFilledRounded(rect, color, Ui.WhiteTextureId, 7, Draw.GetClipRect());
        if (w > 565)
        {
            var money = new UiRect(viewport.X + w - 219, viewport.Y + 14, 205, 35);
            Panel(money, dark);
            Text(money, $"$ {map.Cash}      {map.NetIncome:+0;-0;0} / day", yellow, 15);
        }
        var stats = new UiRect(viewport.X + 14, viewport.Y + 54, Math.Min(w - 28, 545), 30);
        Panel(stats, dark);
        Text(stats, $"Beds  {map.Housing}      Jobs  {map.Jobs}      Power  {map.Power}      Parks  {map.Parks}      Capacity  {map.Capacity}", light);
        float pitch = CityGame.ToolSlot(w, h, 0).Width;
        for (int i = 0; i < CityGame.Tools.Length; i++)
        {
            var type = CityGame.Tools[i];
            var rect = CityGame.ToolSlot(w, h, i);
            rect = rect with { X = rect.X + viewport.X, Y = rect.Y + viewport.Y };
            bool selected = type == city.Tool;
            if (selected) Panel(new(rect.X - 2, rect.Y - 2, rect.Width + 4, rect.Height + 4), mint);
            Panel(rect, selected ? new(25, 81, 91) : dark);
            int cost = CityMap.Price(type);
            if (pitch >= 76) Town.Thumbnail(Draw, type, new(rect.X + 1, rect.Y + 7, 34, 40));
            float offset = pitch >= 76 ? 31 : 0;
            var title = new UiRect(rect.X + offset, rect.Y + 7, rect.Width - offset - 2, 21);
            Text(title, type.ToString(), light, 12);
            Text(title with { Y = title.Y + 19 }, "$" + cost, cost > map.Cash ? new(250, 126, 108) : yellow, 12);
        }
        float width = Math.Min(w - 20, 485);
        var hint = new UiRect(viewport.X + (w - width) * .5f, viewport.Y + h - 148, width, 27);
        Panel(hint, dark);
        Text(hint, city.Hint + "     ·     Q / E   Select     Space   Build     X   Clear", light, 12);
    }
}
