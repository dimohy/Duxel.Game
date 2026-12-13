using System.Numerics;
using Duxel.Core;
using Duxel.Game.Content;

namespace Duxel.GameStudio;

/// <summary>The board and thumbnails share the same vector artwork at different camera scales.</summary>
internal readonly struct OrbitArt(StudioCanvas canvas, UiCamera2D camera, float time)
{
    private static readonly UiColor Deep = new(7, 16, 35), Ink = new(12, 32, 58), Brass = new(192, 120, 52),
        Ivory = new(255, 243, 193), Gold = new(250, 191, 90), Teal = new(94, 239, 221),
        Line = new(116, 188, 210, 55), Shade = new(3, 10, 22, 150), Pink = new(250, 111, 124);

    private UiDrawListBuilder List => canvas.Draw;
    private UiVector2 P(Vector2 point) => camera.WorldToScreen(new(point.X, point.Y));
    private void Stroke(Vector2 a, Vector2 b, UiColor color, float width = 1) =>
        List.AddLine(P(a), P(b), color, Math.Max(.75f, width * camera.Zoom));
    private void Dot(Vector2 center, float radius, UiColor color) =>
        List.AddCircleFilled(P(center), radius * camera.Zoom, color, canvas.Ui.WhiteTextureId, radius > 8 ? 36 : 12);
    private void Ring(Vector2 center, float radius, UiColor color, float width = 1) =>
        List.AddCircle(P(center), radius * camera.Zoom, color, Math.Clamp((int)(radius * 1.9f), 20, 150),
            Math.Max(.75f, width * camera.Zoom));
    private void Round(float x, float y, float width, float height, UiColor color, float radius)
    {
        var p = P(new(x, y));
        List.AddRectFilledRounded(new(p.X, p.Y, width * camera.Zoom, height * camera.Zoom), color,
            canvas.Ui.WhiteTextureId, radius * camera.Zoom, List.GetClipRect());
    }
    private static Vector2 Direction(float angle) => new(MathF.Cos(angle), MathF.Sin(angle));

    public void Board()
    {
        var clip = camera.Viewport;
        List.AddRectFilledMultiColor(clip, new(13, 25, 49), new(18, 42, 59), new(7, 15, 34), new(9, 21, 39));
        Round(19, 46, 922, 573, Shade, 32);
        Round(20, 41, 920, 572, new(58, 76, 92), 31);
        Round(22, 43, 916, 568, new(24, 45, 65), 29);
        Round(27, 48, 906, 558, Brass, 24);
        Round(29, 50, 902, 554, Deep, 23);
        var p = P(new(45, 64));
        List.AddRectFilledMultiColor(new(p.X, p.Y, 870 * camera.Zoom, 530 * camera.Zoom),
            new(16, 38, 66), new(15, 68, 84), new(22, 28, 65), new(21, 50, 85));

        Vector2 center = new(480, 329);
        for (int k = 0; k < 5; ++k) Ring(center, 53 + k * 46, Line);
        Ring(center, 244, Line, 2);
        for (int i = 0; i < 120; i++)
        {
            var d = Direction(i * MathF.Tau / 120);
            Stroke(center + d * (i % 5 == 0 ? 221 : 232), center + d * 237, Line, i % 5 == 0 ? 2 : 1);
            if (i % 15 == 0) Stroke(center + d * 22, center + d * 216, Line);
        }
        for (int i = 0; i < 4; ++i)
        {
            var dir = Direction(i * MathF.PI / 2);
            Vector2 side = new(-dir.Y * 13, dir.X * 13);
            List.AddTriangleFilled(P(center), P(center + dir * 75), P(center + side), new(174, 226, 228, 36));
            List.AddTriangleFilled(P(center), P(center + dir * 75), P(center - side), new(112, 173, 210, 32));
        }
        Ring(center, 13, Line, 2);
    }

    public void Stars()
    {
        uint state = 7291;
        for (int i = 0; i < 245; i++)
        {
            state = unchecked(state * 1664525 + 1013904223);
            Vector2 star = new(64 + state % 829, 80 + (state >> 13) % 499);
            if (i % 9 == 0)
            {
                float arm = 3.1f + 1.2f * MathF.Sin(time * 2 + i);
                Stroke(star - new Vector2(arm, 0), star + new Vector2(arm, 0), new(153, 207, 235, 142));
                Stroke(star - new Vector2(0, arm), star + new Vector2(0, arm), new(153, 207, 235, 142));
            }
            else Dot(star, .55f + state % 3 * .32f, new(141, 219, 239, 123));
        }
        // A short row of chevrons on each open side indicates the turns.
        for (int i = 0; i < 3; i++)
        {
            Turn(new(767, 218 + 16 * i));
            Turn(new(175, 401 + 16 * i));
        }
    }

    private void Turn(Vector2 p)
    {
        Stroke(p - new Vector2(10, 5), p + new Vector2(0, 3), new(127, 224, 225, 122), 3);
        Stroke(p + new Vector2(0, 3), p + new Vector2(10, -5), new(127, 224, 225, 122), 3);
    }

    public void Trail(Vector2[] trail, int start)
    {
        for (int i = 1; i < trail.Length; i++)
        {
            float u = (float)i / trail.Length;
            Dot(trail[(i + start) % trail.Length], 2 + u * 9, new(98, 236, 243, (byte)(u * 100)));
        }
    }

    private void Star(Vector2 c, float radius)
    {
        for (int i = 0; i < 5; i++)
        {
            float a = MathF.Tau * i / 5 - MathF.PI / 2;
            var tip = c + Direction(a) * radius;
            var l = c + Direction(a - MathF.PI / 5) * (.46f * radius);
            var r = c + Direction(a + MathF.PI / 5) * (.46f * radius);
            List.AddTriangleFilled(P(l), P(tip), P(c), Ivory);
            List.AddTriangleFilled(P(r), P(tip), P(c), Gold);
        }
    }

    public void Burst(Vector2 c, float age)
    {
        if (age >= .6f) return;
        Ring(c, 15 + age * 72, new(255, 219, 101, (byte)(200 - age * 320)), 2);
        for (int i = 0; i < 6; i++)
            Star(c + Direction(i * MathF.Tau / 6 + age) * (20 + age * 65), 7 - 11 * age);
    }

    private void Rail(Vector2 c, Vector2 size, float angle, UiColor tint, bool hot)
    {
        var right = Direction(angle);
        Vector2 down = new(-right.Y, right.X);
        if (size.Y > size.X)
        {
            (right, down) = (down, -right);
            size = new(size.Y, size.X);
        }
        var edge = right * (size.X * .5f);
        var a = c - edge;
        var b = c + edge;
        float h = size.Y;
        Stroke(a + new Vector2(0, 5), b + new Vector2(0, 5), Shade, h + 3);
        Stroke(a, b, Deep, h + 2);
        Stroke(a, b, hot ? Ivory : tint == StudioCanvas.White ? Brass : tint, h);
        Stroke(a - down * (h * .1f), b - down * (h * .1f), Gold, h * .7f);
        Stroke(a - down * (h * .3f), b - down * (h * .3f), Ivory, h * .13f);
        Stroke(a, b, new(118, 71, 45), h * .36f);
        Stroke(a, b, new(38, 65, 82), h * .22f);
        Pin(a + right * (h * .42f), h * .31f);
        Pin(b - right * (h * .42f), h * .31f);
    }

    private void Pin(Vector2 c, float r)
    {
        Dot(c, r, Deep);
        Dot(c, r * .78f, Gold);
        Dot(c - new Vector2(.15f, .15f) * r, r * .52f, Ivory);
        Stroke(c - new Vector2(.36f, .36f) * r, c + new Vector2(.36f, .36f) * r, Brass, r * .2f);
    }

    public void DrawNode(string kind, Vector2 c, Vector2 size, float angle, UiColor tint, bool open, bool hot)
    {
        float r = MathF.Min(size.X, size.Y) * .5f;
        float beat = .5f + .5f * MathF.Sin(time * 3.8f + c.X);
        var offset = new Vector2(0, r * .17f);
        switch (kind)
        {
            case "Rail": Rail(c, size, angle, tint, hot); break;
            case "Nova":
                Dot(c, r * (1.7f + beat * .4f), new(255, 182, 62, 22));
                Dot(c, r * 1.33f, new(255, 202, 98, 39));
                Ring(c, r * 1.22f, new(255, 222, 143, 138));
                Star(c, r * (.93f + beat * .09f));
                break;
            case "Void":
                Ring(c, r * 1.26f, new(255, 103, 116, 70), 3);
                Dot(c, r, Pink);
                Dot(c, r * .91f, new(111, 37, 77));
                Dot(c + offset, r * .75f, Deep);
                for (int i = 0; i < 3; i++)
                {
                    float t = time * 1.85f + i * MathF.Tau / 3;
                    Stroke(c + Direction(t) * r * .7f, c + Direction(t + .48f) * r * .43f, Pink, 2);
                }
                break;
            case "Pin": Pin(c, r); break;
            case "Orb":
                Dot(c + offset, r * 1.13f, Shade);
                Dot(c, r * 1.6f, new(61, 230, 255, 48));
                Dot(c, r, new(31, 109, 155));
                Dot(c - offset, r * .87f, tint == StudioCanvas.White ? Teal : tint);
                Dot(c - new Vector2(.15f, .29f) * r, r * .62f, new(147, 253, 234));
                Dot(c - new Vector2(.31f, .46f) * r, r * .25f, StudioCanvas.White);
                Ring(c, r, new(207, 255, 242), 1.5f);
                break;
            case "Gate":
                Dot(c + offset, r, Shade);
                Ring(c, r * 1.13f, open ? Teal : Gold, 2);
                Dot(c, r, open ? Teal : Brass);
                Dot(c, r * .89f, Deep);
                Ring(c, r * .76f, open ? Teal : Gold, 2);
                for (int i = 0; i < 8; i++) Dot(c + Direction(time * .63f + i * MathF.Tau / 8) * r, r * .09f, Ivory);
                if (open) Star(c, r * .56f);
                else
                {
                    Ring(c - new Vector2(0, r * .18f), r * .19f, Gold, r * .09f);
                    Round(c.X - r * .3f, c.Y - r * .085f, r * .6f, r * .45f, Gold, r * .08f);
                    Dot(c + new Vector2(0, r * .11f), r * .07f, Deep);
                }
                break;
            case "Moon":
                Dot(c, r, new(152, 183, 206));
                Dot(c + new Vector2(.31f, -.18f) * r, r * .9f, Ink);
                break;
            default:
                Dot(c + offset, r + 2, Shade);
                Dot(c, r, hot ? Ivory : tint == StudioCanvas.White ? new(69, 153, 175) : tint);
                Dot(c - offset * .45f, r * .87f, Ink);
                Ring(c - offset * .45f, r * .85f, Teal, 2);
                Dot(c - offset, r * .63f, new(28, 106, 132));
                Ring(c - offset, r * .6f, new(127, 223, 215), 1.3f);
                Pin(c - offset, r * .36f);
                break;
        }
    }

    public void Draw(SceneNode node, Matrix3x2 world, bool open, bool hot)
    {
        if (node.Texture != null)
        {
            canvas.Begin(camera);
            canvas.Prop(node, world, time);
            canvas.End();
            return;
        }
        var size = node.Size * new Vector2(new Vector2(world.M11, world.M12).Length(), new Vector2(world.M21, world.M22).Length());
        DrawNode(node.Kind, world.Translation, size, MathF.Atan2(world.M12, world.M11), node.Tint, open, hot);
    }
}
