using System.Numerics;
using Duxel.App;
using Duxel.Core;
using Duxel.Game;

internal static partial class Program
{
    private static void MeshGpuTests()
    {
        var screen = new MeshProbe();
        var options = GameWindow.Options(screen, "Duxel mesh test", 800, 600);
        DuxelApp.Run(options with
        {
            Window = options.Window with { WindowCreated = handle => screen.Window = handle, CanClose = screen.CanClose },
            Frame = options.Frame with { Capture = screen.Capture }
        });
        Check(screen.Complete, "Native probe completed");
        Check(screen.CloseRequests == 2, "Platform vetoes the first close request and accepts the second");
    }

    private sealed class MeshProbe : UiScreen
    {
        private readonly UiMeshGeometry _quad = TestQuad(), _skin = TestQuad(true);
        private readonly MeshBatch _batch = new();
        private readonly Matrix4x4[] _pose = [Matrix4x4.Identity, Matrix4x4.CreateTranslation(2, 0, 0)];
        private readonly UiImageData[] _images = new UiImageData[2];
        private int _received, _frames;
        private UiTextureId _texture;
        private ulong _uploaded;
        private int _settled;
        public DuxelFrameCapture Capture { get; } = new();
        public bool Complete { get; private set; }
        public nint Window;
        public int CloseRequests;
        public bool CanClose() => Interlocked.Increment(ref CloseRequests) > 1;

        public override void Render(UiImmediateContext ui)
        {
            if (!ui.IsPresentationPass) return;
            if (++_frames > 240) throw new TimeoutException("Mesh capture or window close did not finish.");
            if (Complete) { DuxelApp.RequestFrame(); return; }
            var size = ui.GetMainViewport().Size;
            var rect = new UiRect(size.X * .1f, size.Y * .1f, size.X * .8f, size.Y * .8f);
            var camera = Camera3D.Orthographic(rect, new(0, 0, 5), default, 6);
            ui.GetWindowDrawList().AddRectFilled(new(0, 0, size.X, size.Y), new UiColor(9, 13, 21), ui.WhiteTextureId);
            var metrics = ui.GetRendererFrameMetrics();
            if (metrics.MeshGeometryUploadBytes > 0) _uploaded = metrics.MeshGeometryUploadBytes;
            if (metrics.MeshInstances > 0 && metrics.MeshGeometryUploadBytes == 0) _settled++;
            if (_frames == 3) CloseProbe.Request(Window);
            if (_frames == 1)
            {
                _texture = new TextureStore(ui).Add("yellow", new(1, 1, [255, 255, 0, 255])).TextureId;
            }
            int received = Volatile.Read(ref _received);
            if (received == 2 && _settled >= 3 && Volatile.Read(ref CloseRequests) == 1)
            {
                Check(metrics.DepthAllocatedBytes > 0 && metrics.MeshDrawCalls == 3 && metrics.MeshInstances == 10 &&
                    metrics.MeshTriangles == 20, $"Depth + instancing draws={metrics.MeshDrawCalls} instances={metrics.MeshInstances} faces={metrics.MeshTriangles}");
                Check(_uploaded > 0 && metrics.MeshInstanceUploadBytes > 0 && metrics.MeshGeometryUploadBytes == 0,
                    $"Geometry resident after {_uploaded} bytes, dynamic mesh stream {metrics.MeshInstanceUploadBytes} bytes");
                bool Color(int frame, float x, float y, byte red, byte green, byte blue)
                {
                    var image = _images[frame];
                    camera.Project(new(x, y, 0), out var point);
                    int start = ((int)(point.Y * image.Height / size.Y) * image.Width + (int)(point.X * image.Width / size.X)) * 4;
                    var actual = image.RgbaPixels.AsSpan(start, 3);
                    if (Math.Abs(actual[0] - red) < 10 && Math.Abs(actual[1] - green) < 10 && Math.Abs(actual[2] - blue) < 10) return true;
                    throw new InvalidOperationException($"Unexpected pixel {x},{y} = {actual[0]},{actual[1]},{actual[2]}.");
                }
                Check(Color(0, 0, 0, 255, 0, 0) && Color(0, -.8f, 0, 0, 0, 255), "Near instance occludes later far instance");
                Check(Color(0, 1.5f, 0, 0, 255, 0) && Color(1, -1.5f, 0, 0, 255, 0) &&
                    Color(1, 1.5f, 0, 0, 0, 255), "Weighted two-joint GPU animation across captures");
                Check(Color(0, 0, 1.5f, 255, 255, 0) && Color(0, 0, -1.5f, 128, 128, 255), "Texture binding and normal shader");
                Check(Color(0, -1.5f, 1.5f, 128, 0, 0) && Color(0, 1.5f, 1.5f, 60, 23, 110),
                    "Directional diffuse lighting and planar shadow projection");
                Check(Color(0, 0, 3.3f, 9, 13, 21), "Oversized mesh clipped to its viewport");
                Check(Color(0, -1.5f, -1.5f, 255, 255, 0) && Color(0, 1.5f, -1.5f, 0, 0, 255) &&
                    Color(0, 3, -1.5f, 255, 255, 0), "Opaque ignores alpha and mask is binary at the cutoff");
                Complete = true;
                CloseProbe.Request(Window);
                DuxelApp.RequestFrame();
                return;
            }
            _pose[1] = Matrix4x4.CreateTranslation(received == 0 ? 2 : -2, 0, 0);
            var light = new Lighting3D(new(0, 1, 1), Vector3.One, 0, 1 / MathF.Sqrt(2));
            _batch.Begin(camera, light);
            Material3D Flat(byte r, byte g, byte b) => Material3D.Solid(new(r, g, b), UiMeshShader.Unlit);
            _batch.Draw(_quad, Matrix4x4.CreateTranslation(0, 0, 1), Flat(255, 0, 0));
            _batch.Draw(_quad, Matrix4x4.CreateScale(10), Flat(0, 0, 255));
            _batch.Draw(_quad, Matrix4x4.CreateTranslation(0, -1.5f, 1), new(Vector4.One, Shader: UiMeshShader.Normals));
            _batch.Draw(_quad, Matrix4x4.CreateTranslation(-1.5f, 1.5f, 1), new(new(1, 0, 0, 1), Roughness: 1));
            var shadow = light.ShadowPlane(0) * Matrix4x4.CreateRotationX(MathF.PI / 2)
                * Matrix4x4.CreateTranslation(1.5f, 1.5f, 1);
            _batch.Draw(_quad, shadow, Material3D.Solid(new(60, 23, 110), UiMeshShader.Shadow));
            _batch.Draw(_skin, Matrix4x4.CreateTranslation(0, 0, 1), Flat(0, 255, 0), _pose);
            _batch.Draw(_quad, Matrix4x4.CreateTranslation(0, 1.5f, 1), new(Vector4.One, _texture, Shader: UiMeshShader.Unlit));
            var mask = new Material3D(new(1, 1, 1, .5f), _texture, AlphaCutoff: .5f, Shader: UiMeshShader.Unlit);
            _batch.Draw(_quad, Matrix4x4.CreateTranslation(-1.5f, -1.5f, 1), mask);
            _batch.Draw(_quad, Matrix4x4.CreateTranslation(1.5f, -1.5f, 1), mask with { AlphaCutoff = .51f });
            _batch.Draw(_quad, Matrix4x4.CreateTranslation(3, -1.5f, 1), mask with { Color = new(1, 1, 1, 0), AlphaCutoff = 0 });
            _batch.End(ui, "MeshProbe");
            if ((_frames == 8 || _frames >= 14 && received == 1) && !Capture.Pending)
            {
                Capture.Request(image =>
                {
                    _images[received] = image;
                    Volatile.Write(ref _received, received + 1);
                });
            }
            DuxelApp.RequestFrame();
        }
    }
}
