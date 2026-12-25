using System.Numerics;
using Duxel.App;
using Duxel.Core;
using Duxel.Game;

internal static partial class Program
{
    private static void MeshEffectTests(int samples)
    {
        var screen = new EffectProbe();
        var options = GameWindow.Options(screen, "Duxel mesh effects", 800, 600);
        DuxelApp.Run(options with
        {
            Renderer = options.Renderer with { MsaaSamples = samples },
            Frame = options.Frame with { Capture = screen.Capture }
        });
        Check(screen.Complete, $"Mesh effects capture completed at requested MSAA {samples}");
    }

    private sealed class EffectProbe : UiScreen
    {
        private enum Step { Plain, Shadow, Moved, Cutout, Lamp, Cells, Grade, Both, Resize, Off, Done }

        private readonly UiMeshGeometry _quad = TestQuad(), _skin = TestQuad(true);
        private readonly MeshBatch _batch = new();
        private readonly UiLightGrid _cells = TestCells();
        private readonly Matrix4x4[] _pose = [Matrix4x4.Identity, Matrix4x4.Identity];
        private readonly UiImageData[] _images = new UiImageData[(int)Step.Done];
        private readonly Camera3D[] _cameras = new Camera3D[(int)Step.Done];
        private readonly UiRendererFrameMetrics[] _metrics = new UiRendererFrameMetrics[(int)Step.Done];
        private int _received, _frames, _settle;
        private UiVector2 _size;
        public DuxelFrameCapture Capture { get; } = new();
        public bool Complete { get; private set; }

        public override void Render(UiImmediateContext ui)
        {
            if (!ui.IsPresentationPass || Complete) return;
            if (++_frames > 300) throw new TimeoutException("Timed out capturing mesh effects.");
            int received = Volatile.Read(ref _received);
            var step = (Step)received;
            if (step == Step.Done)
            {
                Verify();
                Complete = true;
                DuxelApp.Exit();
                return;
            }
            _size = ui.GetMainViewport().Size;
            float inset = step == Step.Resize ? .2f : .1f;
            var area = new UiRect(_size.X * inset, _size.Y * inset, _size.X * (1 - 2 * inset), _size.Y * (1 - 2 * inset));
            var camera = Camera3D.Orthographic(area, new(0, 0, 5), Vector3.Zero, 6);
            _cameras[received] = camera;
            ui.GetWindowDrawList().AddRectFilled(new(0, 0, _size.X, _size.Y), new(17, 32, 49), ui.WhiteTextureId);
            DrawScene(camera, step);
            _batch.End(ui, "Effects");
            camera.Project(new(2.5f, 1.5f, 0), out var hud);
            ui.GetWindowDrawList().AddRectFilled(new(hud.X - 8, hud.Y - 8, 16, 16), new(240, 31, 76), ui.WhiteTextureId);
            if (++_settle >= 7 && !Capture.Pending)
            {
                _metrics[received] = ui.GetRendererFrameMetrics();
                if (!Capture.Request(image =>
                {
                    _images[received] = image;
                    _settle = 0;
                    Volatile.Write(ref _received, received + 1);
                })) throw new InvalidOperationException("Cannot request effects frame.");
            }
            DuxelApp.RequestFrame();
        }

        private void DrawScene(Camera3D camera, Step step)
        {
            var light = new Lighting3D(new(1, 0, 1), Vector3.One, .2f, .6f);
            if (step is Step.Shadow or Step.Moved or Step.Cutout or Step.Both or Step.Resize)
                light = light with { ShadowMap = light.SunShadows(Vector3.Zero, 10, .94f, step == Step.Resize ? 256 : 512) };
            if (step == Step.Lamp)
                light = light with { PointLight = new(new(0, 0, .7f), 2, new(1, 0, 0), .78f) };
            if (step == Step.Cells)
                light = light with { LightGrid = new(_cells) { Center = Vector3.Zero, IndoorColor = new(.05f) } };
            if (step is Step.Grade or Step.Both or Step.Resize)
                light = light with { PostEffects = new(-.5f, -1, .8f, .1f) };
            _batch.Begin(camera, light);
            _batch.Draw(_quad, Matrix4x4.CreateScale(6.8f, 4.4f, 1), new(new(.8f, .6f, .4f, 1), Roughness: 1));
            // The two-joint skin moves to x=+1 or -1 at z=1. Its projected shadow lands at x=0 or -2.
            _pose[1] = Matrix4x4.CreateTranslation((step == Step.Moved ? -1 : 1) / .75f, 0, 0);
            var tint = new Vector4(.1f, 1, .1f, step == Step.Cutout ? 0 : 1);
            _batch.Draw(_skin, Matrix4x4.CreateTranslation(0, 0, 1), new(tint, AlphaCutoff: .5f), _pose);
        }

        private Vector3 Pixel(Step step, float x = 0, float y = 0)
        {
            var image = _images[(int)step];
            _cameras[(int)step].Project(new(x, y, 0), out var point);
            var offset = ((int)(point.Y * image.Height / _size.Y) * image.Width + (int)(point.X * image.Width / _size.X)) * 4;
            var rgb = image.RgbaPixels.AsSpan(offset, 3);
            return new(rgb[0], rgb[1], rgb[2]);
        }

        private void Verify()
        {
            var plain = Pixel(Step.Plain);
            var shadow = Pixel(Step.Shadow);
            var lamp = Pixel(Step.Lamp);
            var grade = Pixel(Step.Grade);
            Check(plain.X > 85 && shadow.X < plain.X * .5f && shadow.X > 10,
                $"Shadow map attenuates direct sunlight while retaining ambient light {plain} -> {shadow}");
            Check(Vector3.Distance(plain, Pixel(Step.Moved)) < 4 && Pixel(Step.Moved, -2).X < plain.X * .5f,
                "Shadow follows the moving two-joint caster");
            Check(Vector3.Distance(plain, Pixel(Step.Cutout)) < 4,
                "Alpha-tested holes do not cast opaque shadows");
            Check(lamp.X > plain.X + 45 && Math.Abs(lamp.Y - plain.Y) < 3 &&
                Vector3.Distance(plain, Pixel(Step.Lamp, -2.6f)) < 4, $"Point light respects color and range {lamp}");
            VerifyCells(plain);
            Check(Math.Abs(grade.X - grade.Z) < 3 && grade.X < plain.Y && Pixel(Step.Grade, -3, -2).X < grade.X * .65f,
                $"Resolved post effects adjust saturation, exposure and vignette {grade}");
            Check(Pixel(Step.Both).X < grade.X * .55f && Pixel(Step.Resize).X < grade.X * .55f,
                "Shadow map and post effects compose across target size changes");
            foreach (var step in new[] { Step.Both, Step.Resize })
            {
                var m = _metrics[(int)step];
                Check(m.ShadowDrawCalls == 2 && m.MeshDrawCalls == 2 && m.MeshPostPasses == 1 && m.MeshEffectTargetBytes > 0,
                    $"Mesh effect counts {step}, shadow={m.ShadowDrawCalls} mesh={m.MeshDrawCalls} post={m.MeshPostPasses} targets={m.MeshEffectTargetBytes}");
                Check(Vector3.Distance(Pixel(step, 2.5f, 1.5f), new(240, 31, 76)) < 4 &&
                    Vector3.Distance(Pixel(step, 0, 2.8f), new(17, 32, 49)) < 4,
                    "Post effects leave the sky and HUD unchanged");
            }
            var off = _metrics[(int)Step.Off];
            Check(off.ShadowDrawCalls == 0 && off.MeshPostPasses == 0 && off.MeshEffectTargetBytes == 0 &&
                Vector3.Distance(plain, Pixel(Step.Off)) < 3, "Disable mesh effects and return to the original direct draw");
        }

        private void VerifyCells(Vector3 plain)
        {
            Vector3 open = Pixel(Step.Cells, 2.6f), room = Pixel(Step.Cells, -2.6f);
            Check(Vector3.Distance(plain, open) < 2 && room.X > plain.X * 1.4f && room.Y < plain.Y * .6f,
                $"A light grid keeps open country and lights a room {plain} -> {room}");
            var surface = new UiOffscreenSurface(800, 600);
            var camera = Camera3D.Orthographic(new(0, 0, 800, 600), new(0, 0, 5), Vector3.Zero, 6);
            DrawScene(camera, Step.Cells);
            _batch.End(surface, 0);
            foreach (float x in new[] { -2.6f, -1, 0, 1, 2.6f })
            {
                camera.Project(new(x, .1f, 0), out var point);
                var color = surface.RgbaPixels.Slice(((int)point.Y * surface.Width + (int)point.X) * 4, 3);
                Check(Vector3.Distance(Pixel(Step.Cells, x, .1f), new(color[0], color[1], color[2])) < 4,
                    $"The offscreen batch reads the same light at {x}");
            }
        }
    }
}
