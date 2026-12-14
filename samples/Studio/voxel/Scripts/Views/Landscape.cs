using System.Numerics;
using Duxel.Core;
using Duxel.Game;
using static System.MathF;

public sealed partial class Game
{
    private static readonly UiMeshGeometry Cube = MeshBuilder.Cube();
    private readonly MeshBatch _batch = new();

    private static UiColor Rgb(uint rgb, byte alpha = 255) => new((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb, alpha);

    public override void Draw(UiImmediateContext ui, UiRect viewport)
    {
        var camera = Camera();
        var draw = ui.GetWindowDrawList();
        var horizon = viewport.Height * (.5f - .5f * Tan(_pitch) / Tan((_walking ? 1.14f : .78f) * .5f));
        var sky = new UiLinearGradient(new(0, Min(0, horizon - viewport.Height * .38f)), new(0, horizon),
            Rgb(0x388edf), Rgb(0x7eddf3), Rgb(0xffefd0), .65f);
        draw.AddRectFilledGradient(viewport, sky, ui.WhiteTextureId, viewport);
        if (horizon > 0)
        {
            var mist = Rgb(0xc5effe);
            draw.AddRectFilledMultiColor(new(0, horizon, viewport.Width, 70),
                Rgb(0xffefd0), Rgb(0xffefd0), mist, mist);
            draw.AddRectFilled(new(0, horizon + 70, viewport.Width, Max(0, viewport.Height - horizon - 70)),
                mist, ui.WhiteTextureId);
            var sun = new UiVector2(viewport.Width * (.73f + .35f * Sin(_yaw - .48f)), horizon - 54);
            draw.AddRectFilledRadialGradient(viewport, new(sun, 112, Rgb(0xfff4bc, 231), Rgb(0xffe699, 94),
                Rgb(0xffedd3, 0), .26f), ui.WhiteTextureId, viewport);
            draw.AddCircleFilled(sun, 23, Rgb(0xfffcdd), ui.WhiteTextureId, 40);
        }

        var fx = Document.Effects;
        var light = new Lighting3D(Vector3.TransformNormal(new(-.43f, 1, .63f),
            Matrix4x4.CreateRotationY(fx.SunAngle * PI / 180)), new(1, .96f, .86f),
            fx.Ambient, fx.SunIntensity, new(.73f, .89f, .96f), _walking ? 18 : _distance + 21, .017f);
        light = light with
        {
            ShadowMap = fx.Shadows ? light.SunShadows(new(0, 8, 0), 72, fx.ShadowStrength, fx.ShadowResolution) : default,
            PostEffects = fx.PostProcessing ? fx.Post : default
        };
        _batch.Begin(camera, light);
        SeaAndSky();
        var stats = _world.Draw(_batch);
        _batch.End(ui, "Tidekeep");
        if (_hit is { } hit) Outline(draw, camera, hit.Cell);
        Hud(ui, stats);
    }

    private void SeaAndSky()
    {
        void Box(float x, float y, float z, float w, float h, float d, uint rgb, bool lit = true)
        {
            var world = Matrix4x4.CreateScale(w, h, d) * Matrix4x4.CreateTranslation(x, y, z);
            _batch.Draw(Cube, world, Material3D.Solid(Rgb(rgb), lit ? UiMeshShader.Lit : UiMeshShader.Unlit));
        }

        Box(0, -.68f, 0, 880, 1, 880, 0x22add1, false);
        for (int n = 0; n < 290; n++)
        {
            float x = (n * 571 % 157) - 78, z = n * 167 % 101 - 50;
            if (x * x / 871 + z * z / 576 < 1) continue;
            float wave = Sin(n * 17f + _seconds * 1.25f);
            Box(x + wave, -.135f, z, 2.8f + 1.5f * wave, .035f, .43f,
                n % 5 == 0 ? 0xd1f6ebU : n % 3 == 0 ? 0x65e3e0U : 0x199dc6U, false);
        }

        for (int n = 0; n < 12; n++)
        {
            float a = n * 2.4f;
            float radius = 90 + n * 51 % 70;
            float x = radius * Sin(a), z = radius * Cos(a);
            int h = 7 + n * 17 % 22;
            for (int s = -3; s <= 3; s++)
            {
                float peak = h * (1 - .24f * Abs(s)) * (.83f + .17f * Sin(n + s * 37));
                float offset = x + 5 * s;
                Box(offset, peak * .5f, z, 9, peak, 13, 0x52779b);
                Box(offset, peak, z, 7.5f, 2, 11, 0x539c83);
                Box(offset, peak * .25f, z + 5, 11, peak * .5f, 10, 0x698a90);
                if ((s + n) % 2 == 0)
                {
                    Box(offset, peak + 2, z + 3, 3.6f, 5, 3.6f, 0x297563);
                    Box(offset, peak + 5, z + 3, 2, 3, 2, 0x327e63);
                }
            }
        }
        for (int n = 0; n < 14; n++)
        {
            float a = n * 2.4f + _seconds * .002f;
            float x = Sin(a) * 120, z = Cos(a) * 120, y = 23 + n * 13 % 19;
            Box(x, y, z, 23, 2.4f, 10, 0xfffbec, false);
            Box(x + 4, y + 1, z, 12, 4, 8, 0xfffef8, false);
            Box(x - 3, y + 2, z, 7, 7, 8, 0xfffff5, false);
        }
    }

    private static void Outline(UiDrawListBuilder draw, Camera3D camera, VoxelCoord cell)
    {
        Span<UiVector2> corners = stackalloc UiVector2[8];
        for (int i = 0; i < 8; i++)
        {
            Vector3 p = cell.Origin + new Vector3(i & 1, (i >> 1) & 1, (i >> 2) & 1);
            if (!camera.Project(p, out corners[i])) return;
            for (int bit = 1; bit <= 4; bit *= 2)
                if ((i & bit) != 0)
                {
                    draw.AddLine(corners[i], corners[i ^ bit], Rgb(0x14213d, 160), 3.3f);
                    draw.AddLine(corners[i], corners[i ^ bit], Rgb(0xfff6ba), 1.65f);
                }
        }
    }
}
