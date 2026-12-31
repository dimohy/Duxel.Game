using System.Numerics;
using Duxel.Core;

namespace Duxel.Game.Content;

/// <summary>Depth from a stationary lamp. Depth and geometry are regenerated at the same pose as the camera.
/// The source radius and distance to blockers determine the width of the penumbra.</summary>
internal sealed class FilmLightShadow
{
    private const int Resolution = 1024;
    private readonly MeshBatch _batch = new();
    private readonly UiOffscreenSurface _map = new(Resolution, Resolution);
    private readonly Camera3D _camera;
    private readonly float _size, _scale, _a, _b;
    private readonly bool _sun;

    private static readonly Vector2[] Samples = Enumerable.Range(0, 24).Select(i =>
    {
        float r = MathF.Sqrt((i + .5f) / 24f);
        var (s, c) = MathF.SinCos(i * 2.39996323f);
        return new Vector2(c, s) * r;
    }).ToArray();

    public FilmLightShadow(Vector3 eye, Vector3 forward, bool sun, float radius, Vector3 center, float extent)
    {
        _sun = sun;
        _size = radius;
        if (sun) eye = center - forward * extent;
        float distance = (center - eye).Length();
        var dir = distance < 1e-5f ? (forward == Vector3.Zero ? -Vector3.UnitY : forward) : (center - eye) / distance;
        float near = Math.Max(.001f, Math.Max(distance - extent, extent * .0001f)), far = distance + 2 * extent;
        float half = MathF.Asin(Math.Min(.98f, .5f * extent / Math.Max(distance, .0001f)));
        var projection = sun
            ? Matrix4x4.CreateOrthographic(extent, extent, near, far)
            : Matrix4x4.CreatePerspectiveFieldOfView(Math.Max(.01f, half * 2), 1, near, far);
        _camera = new Camera3D(new(0, 0, Resolution, Resolution), eye, eye + dir,
            MathF.Abs(dir.Y) > .98f ? Vector3.UnitZ : Vector3.UnitY, projection);
        _scale = Resolution * .5f * projection.M11;
        _a = -projection.M33;
        _b = -projection.M43;
    }

    public void Draw(GltfPose pose, ReadOnlySpan<UiTextureId> textures, Func<UiTextureId, UiImageData> pixels)
    {
        _map.Depth.Fill(1);
        _batch.Begin(_camera, Lighting3D.Daylight);
        pose.DrawFilm(_batch, textures, shadowPass: true);
        _batch.EndDepth(_map, pixels);
    }

    public float Visibility(Vector3 position, Vector3 normal, float cosine)
    {
        var clip = Vector4.Transform(new Vector4(position, 1), _camera.ViewProjection);
        if (clip.W <= 0 || clip.Z <= 0 || clip.Z >= clip.W) return 1;
        float pixel = clip.W / _scale;
        // Bias along the geometric surface, without permanently separating feet from the floor.
        clip = Vector4.Transform(new Vector4(position + normal * (pixel * 1.25f), 1), _camera.ViewProjection);
        if (clip.W <= 0) return 1;
        var point = new Vector2(clip.X, -clip.Y) * (.5f * Resolution / clip.W) + new Vector2(.5f * Resolution);
        if (point.X < 0 || point.Y < 0 || point.X >= Resolution || point.Y >= Resolution) return 1;
        var samples = _map.Depth;
        float focus = _sun ? (clip.Z + _b) / _a : clip.W;
        float slope = MathF.Sqrt(Math.Max(0, 1 - cosine * cosine)) / Math.Max(.25f, cosine);
        float bias = pixel * (.7f + slope * .5f);
        float radius = 1.15f;
        if (!_sun && _size > 0)
        {
            // Search near the receiver first. Reject coplanar samples at grazing angles.
            float span = Math.Clamp(_size / pixel * .055f, 1, 32);
            float sum = 0;
            int count = 0;
            for (int i = 0; i < 12; i++)
            {
                float offset = i < 3 ? 1 : span;
                Vector2 q = point + Samples[2 * i] * offset;
                int x = (int)q.X, y = (int)q.Y;
                if ((uint)x >= Resolution || (uint)y >= Resolution) continue;
                float z = samples[y * Resolution + x];
                if (z >= 1) continue;
                float blocker = _b / (_a - z);
                if (focus - blocker <= bias + pixel * offset * slope * .72f) continue;
                sum += blocker;
                count++;
            }
            if (count == 0) return 1;
            float depth = sum / count;
            radius = Math.Clamp(_size * (focus - depth) / (Math.Max(.001f, depth) * pixel), 1.15f, Resolution * .12f);
        }
        int total = 0;
        foreach (var tap in Samples)
        {
            var q = point + tap * radius;
            int x = (int)q.X, y = (int)q.Y;
            if ((uint)x >= Resolution || (uint)y >= Resolution) continue;
            float value = samples[y * Resolution + x];
            float separation = bias + pixel * radius * slope * .65f;
            if (_sun ? value < clip.Z - _a * separation :
                value < _a - _b / Math.Max(.000001f, focus - separation)) ++total;
        }
        return 1 - total / (float)Samples.Length;
    }
}
