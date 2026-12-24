using System.Numerics;
using Duxel.App;
using Duxel.Core;
using Duxel.Game;

internal static partial class Program
{
    /// <summary>Skipping casters must not change a single pixel. Drawing the nearest groups first may change the few
    /// samples where two surfaces cross at exactly the same depth.</summary>
    private static void MeshSceneTests(int samples)
    {
        var screen = new SceneProbe();
        var options = GameWindow.Options(screen, "Duxel mesh scenes", 800, 600);
        DuxelApp.Run(options with
        {
            Renderer = options.Renderer with { MsaaSamples = samples },
            Frame = options.Frame with { Capture = screen.Capture }
        });
        Check(screen.Complete, $"Mesh scenes agree at requested MSAA {samples}");
    }

    private sealed class SceneProbe : UiScreen
    {
        /// <summary>Everything in every pass, the batch as it is, its nearest groups first, and no casters outside the view.</summary>
        private enum Way { Everything, Batch, NearestFirst, WithoutCasters, Count }

        private const int Views = 6, Shots = Views * (int)Way.Count;
        private readonly record struct Item(UiMeshGeometry Mesh, Matrix4x4 World, Material3D Material);
        private readonly List<Item> _items = [];
        private readonly MeshBatch _batch = new();
        private readonly UiImageData[] _images = new UiImageData[Shots];
        private readonly UiRendererFrameMetrics[] _metrics = new UiRendererFrameMetrics[Shots];
        private int _received, _frames, _settle;
        public DuxelFrameCapture Capture { get; } = new();
        public bool Complete { get; private set; }

        private void Build(UiTextureId leaf)
        {
            var random = new Random(21);
            float Next(float low, float high) => low + random.NextSingle() * (high - low);
            var quad = TestQuad();
            var cubes = Enumerable.Range(0, 12).Select(_ => MeshBuilder.Cube()).ToArray();
            _items.Add(new(cubes[0], Matrix4x4.CreateScale(70, 1, 70) * Matrix4x4.CreateTranslation(0, -.5f, 0), new(Vector4.One)));
            for (int i = 0; i < 260; i++)
            {
                var place = Matrix4x4.CreateRotationY(Next(0, 6)) * Matrix4x4.CreateTranslation(Next(-26, 26), Next(-.2f, -.01f), Next(-26, 26));
                if (i % 3 == 0) _items.Add(new(quad, Matrix4x4.CreateScale(Next(1, 3)) * Matrix4x4.CreateRotationX(Next(-1, 1))
                    * Matrix4x4.CreateTranslation(0, Next(1, 4), 0) * place, new(Vector4.One, leaf, AlphaCutoff: .5f)));
                else _items.Add(new(cubes[random.Next(cubes.Length)], Matrix4x4.CreateTranslation(0, .5f, 0)
                    * Matrix4x4.CreateScale(Next(.3f, 1.6f), Next(.5f, 6), Next(.3f, 1.6f)) * place,
                    new(new(Next(.4f, 1), Next(.4f, 1), Next(.4f, 1), 1), Roughness: Next(.2f, 1))));
            }
        }

        public override void Render(UiImmediateContext ui)
        {
            if (!ui.IsPresentationPass || Complete) return;
            if (++_frames > 600) throw new TimeoutException("Timed out capturing mesh scenes.");
            if (_items.Count == 0)
            {
                byte[] leaf = [40, 150, 60, 255, 0, 0, 0, 0, 0, 0, 0, 0, 90, 200, 70, 255];
                Build(new TextureStore(ui).Add("leaf", new(2, 2, leaf)).TextureId);
            }
            int shot = Volatile.Read(ref _received);
            if (shot == Shots)
            {
                Verify();
                Complete = true;
                DuxelApp.Exit();
                return;
            }
            var (view, way) = (shot / (int)Way.Count, (Way)(shot % (int)Way.Count));
            var size = ui.GetMainViewport().Size;
            var area = new UiRect(0, 0, size.X, size.Y);
            ui.GetWindowDrawList().AddRectFilled(area, new(17, 32, 49), ui.WhiteTextureId);
            float angle = 1.05f * view;
            var target = new Vector3(3 * MathF.Sin(2 * angle), .8f, 3 * MathF.Cos(3 * angle));
            var eye = target + new Vector3(9 * MathF.Cos(angle), 3.5f + view, 9 * MathF.Sin(angle));
            var camera = view == 2 ? Camera3D.Orthographic(area, eye, target, 9, far: 90) : Camera3D.Perspective(area, eye, target, .9f, far: 90);
            // A low sun throws shadows of 2 to 5 times the height across the view.
            var light = new Lighting3D(new(MathF.Cos(angle * 2.3f + 1), .2f + .06f * view, MathF.Sin(angle * 2.3f + 1)), new(1, .9f, .8f), .4f, .8f);
            light = light with { ShadowMap = light.SunShadows(target, 44, .9f, 1024) };
            if (way == Way.Everything) DrawEverything(ui, camera, light);
            else
            {
                _batch.NearestFirst = way == Way.NearestFirst;
                _batch.Begin(camera, light);
                foreach (var item in _items)
                    if (way != Way.WithoutCasters || camera.Visible(item.Mesh.Minimum, item.Mesh.Maximum, item.World))
                        _batch.Draw(item.Mesh, item.World, item.Material);
                _batch.End(ui, "Scene");
            }
            if (++_settle >= 4 && !Capture.Pending)
            {
                _metrics[shot] = ui.GetRendererFrameMetrics();
                if (!Capture.Request(image =>
                {
                    _images[shot] = image;
                    _settle = 0;
                    Volatile.Write(ref _received, shot + 1);
                })) throw new InvalidOperationException("Cannot request the scene.");
            }
            DuxelApp.RequestFrame();
        }

        private void DrawEverything(UiImmediateContext ui, Camera3D camera, Lighting3D lighting)
        {
            var view = new UiMeshView(camera.ViewProjection, camera.Eye, lighting.Ambient, lighting.ToLight, lighting.Intensity,
                lighting.LightColor, lighting.FogDensity, lighting.FogColor, lighting.FogStart) { ShadowMap = lighting.ShadowMap };
            var scene = new UiLayer3D(Matrix4x4.Identity) { Viewport = camera.Viewport, DepthScopeId = 1 };
            if (ui.BeginLayer("Scene", new(false, 1, default) { Scene3D = scene }))
                foreach (var group in _items.GroupBy(item => (item.Mesh, item.Material.Texture)))
                    ui.SubmitMesh(group.Key.Mesh, view, group.Select(item => new UiMeshInstance(item.World, item.Material.Color,
                        item.Material.Roughness, item.Material.Metallic, item.Material.AlphaCutoff, item.Material.Shader)).ToArray(), group.Key.Texture);
            ui.EndLayer();
        }

        private void Verify()
        {
            for (int view = 0; view < Views; view++)
            {
                int Differ(Way way) => CountDifferences(_images[view * (int)Way.Count].RgbaPixels, _images[view * (int)Way.Count + (int)way].RgbaPixels);
                var (whole, batch) = (_metrics[view * (int)Way.Count], _metrics[view * (int)Way.Count + (int)Way.Batch]);
                Check(Differ(Way.Batch) == 0 && Differ(Way.NearestFirst) <= 20,
                    $"View {view} equals a picture with everything in every pass, {Differ(Way.Batch)} and {Differ(Way.NearestFirst)} pixels differ");
                Check(Differ(Way.WithoutCasters) > 200, $"View {view} shows shadows from outside, {Differ(Way.WithoutCasters)} pixels differ without them");
                Check(batch.MeshInstances < whole.MeshInstances * 3 / 4 && batch.ShadowDrawCalls <= whole.ShadowDrawCalls,
                    $"View {view} draws {batch.MeshInstances} of {whole.MeshInstances} instances, {batch.ShadowDrawCalls} of {whole.ShadowDrawCalls} shadow groups");
            }
        }

        private static int CountDifferences(byte[] a, byte[] b)
        {
            int count = 0;
            for (int i = 0; i < a.Length; i += 4)
                if (!a.AsSpan(i, 4).SequenceEqual(b.AsSpan(i, 4))) count++;
            return count;
        }
    }
}
