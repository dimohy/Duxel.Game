using System.Numerics;
using Duxel.Core;

namespace Duxel.Game;

public sealed partial class FilmPainter
{
    private UiOffscreenSurface? _cast;
    private float[] _soft = [];

    /// <summary>Project the posed mesh onto a horizontal receiver. Blur its union once, so shared edges
    /// and overlapping triangles do not darken the shadow. The painted background keeps its depths.</summary>
    public void GroundShadow(FilmCanvas canvas, UiMeshGeometry mesh, Camera3D camera, Lighting3D lighting,
        UiColor color, int softness = 4, float ground = 0, Matrix4x4? world = null, ReadOnlySpan<Matrix4x4> joints = default)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        ArgumentNullException.ThrowIfNull(mesh);
        if (softness is < 0 or > 128) throw new ArgumentOutOfRangeException(nameof(softness));
        var area = camera.Viewport;
        int left = checked((int)area.X), top = checked((int)area.Y);
        int width = checked((int)area.Width), height = checked((int)area.Height);
        if (area != new UiRect(left, top, width, height) || width <= 0 || height <= 0)
            throw new ArgumentException("Use a camera with an integer pixel viewport.", nameof(camera));
        var view = new UiMeshView(lighting.ShadowPlane(ground) * camera.ViewProjection, camera.Eye, 1,
            lighting.ToLight, 0, Vector3.One, 0, default, 0);
        if (Interlocked.Exchange(ref _busy, 1) != 0) throw new InvalidOperationException("Painter already in use.");
        try
        {
            if (_cast?.Width != width || _cast.Height != height) _cast = new(width, height);
            if (_soft.Length < width * height) _soft = new float[width * height];
            _cast.Clear(default);
            _cast.DrawMesh(mesh, view, [new(world ?? Matrix4x4.Identity, Vector4.One, Shader: UiMeshShader.Unlit)],
                joints: joints, parallelRows: true);
            var pixels = _cast.Colors;
            int r = softness;
            float factor = 1f / (255 * (2 * r + 1) * (2 * r + 1));
            // Sliding sums make the work linear in the number of pixels, even for broad shadows.
            for (int y = 0; y < height; y++)
            {
                int i = y * width, sum = 0;
                for (int x = -r; x < width; x++)
                {
                    if (x + r < width) sum += (int)(pixels[i + x + r].Rgba >> 24);
                    if (x > r) sum -= (int)(pixels[i + x - r - 1].Rgba >> 24);
                    if (x >= 0) _soft[i + x] = sum;
                }
            }
            var target = canvas.Target;
            var output = target.Colors;
            for (int x = 0; x < width; x++)
            {
                if ((uint)(left + x) >= target.Width) continue;
                float sum = 0;
                for (int y = -r; y < height; y++)
                {
                    if (y + r < height) sum += _soft[(y + r) * width + x];
                    if (y > r) sum -= _soft[(y - r - 1) * width + x];
                    if (sum > 0 && y >= 0 && (uint)(top + y) < target.Height)
                        FilmCanvas.Paint(ref output[(y + top) * target.Width + left + x], color, sum * factor);
                }
            }
        }
        finally { Volatile.Write(ref _busy, 0); }
    }
}
