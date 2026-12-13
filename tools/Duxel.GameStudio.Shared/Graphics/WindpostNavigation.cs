using Duxel.Core;
using Duxel.Game;
using static System.MathF;

namespace Duxel.GameStudio;

internal sealed partial class WindpostArt
{
    private static void Navigation(StudioCanvas canvas, WindpostGame game, Camera3D camera)
    {
        if (game.Next < 0 || game.Lost) return;
        var r = camera.Viewport;
        if (r.Width < 360 || r.Height < 175) return;
        var draw = canvas.Draw;
        var white = canvas.Ui.WhiteTextureId;
        var dark = new UiColor(19, 43, 67, 215);
        var amber = C(0xffc44a);
        var target = game.SpatialTransforms[game.Next].Translation;
        var meters = Max(0, game.Position.Z - target.Z);
        var panel = new UiRect(r.X + r.Width - 155, r.Y + 14, 141, 35);
        draw.AddRectFilledRounded(panel, dark, white, 8, draw.GetClipRect());
        canvas.Ui.DrawTextAligned(panel, $"{game.Speed * 3.6f:0} km/h    {meters:0} m", White,
            UiItemHorizontalAlign.Center, UiItemVerticalAlign.Center, 14);
        float width = Min(264, r.Width * .4f);
        float left = r.X + (r.Width - width) * .5f;
        float top = r.Y + 32;
        if (r.Width > 770)
        {
            draw.AddRectFilledRounded(new(left - 11, top - 11, width + 22, 22), dark, white, 11, draw.GetClipRect());
            draw.AddLine(new(left, top), new(left + width, top), new(151, 183, 196), 2);
            for (int i = 0; i < game.Total; i++)
            {
                float x = left + width * (i + .5f) / game.Total;
                draw.AddCircleFilled(new(x, top), i == game.Passed ? 6 : 3.5f, i < game.Passed ?
                    C(0x58efbb) : i == game.Passed ? amber : White, white, 14);
            }
        }
        bool visible = camera.Project(target, out var point);
        if (!visible || point.X < r.X + 32 || point.X > r.X + r.Width - 32 ||
            point.Y < r.Y + 85 || point.Y > r.Y + r.Height - 50)
        {
            var center = new UiVector2(r.X + r.Width / 2, r.Y + r.Height / 2);
            float dx = point.X - center.X, dy = point.Y - center.Y;
            float f = Min((r.Width / 2 - 30) / Max(.001f, Abs(dx)), (r.Height / 2 - 72) / Max(.001f, Abs(dy)));
            var p = new UiVector2(center.X + dx * f, center.Y + dy * f);
            var a = Atan2(dy, dx);
            UiVector2 Arrow(float angle, float length) => new(p.X + Cos(angle) * length, p.Y + Sin(angle) * length);
            draw.AddCircleFilled(p, 18, dark, white, 32);
            draw.AddTriangleFilled(Arrow(a, 11), Arrow(a + 2.4f, 9), Arrow(a - 2.4f, 9), amber);
        }
        if (game.Seconds - game.LastStamp < .72)
        {
            var badge = new UiRect(left, r.Y + 57, width, 30);
            draw.AddRectFilledRounded(badge, dark, white, 12, draw.GetClipRect());
            canvas.Ui.DrawTextAligned(badge, game.LastHit ? "Mail delivered" : "Ring missed",
                game.LastHit ? C(0x70f4be) : C(0xff956d), UiItemHorizontalAlign.Center, UiItemVerticalAlign.Center, 16);
        }
    }
}
