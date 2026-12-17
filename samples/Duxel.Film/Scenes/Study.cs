using System.Numerics;
using Duxel.Core;
using Duxel.Game;
using static System.MathF;

internal sealed partial class Pass
{
    // Both cameras see the same skinned mesh, cloth, lights and shadow map at the same instant.
    private void Study(float seconds, float degrees, UiMeshGeometry mesh, Lighting3D key, Vector3 lamp, float flame)
    {
        if (_weather.CompareAngle is not float other)
        {
            DrawAngle(seconds, degrees, mesh, key, lamp, flame);
            return;
        }

        var output = _g.Target;
        _g.Reset(_ground);
        Panel(degrees, 0);
        Panel(other, _ground.Width);
        _g.Reset(output);

        void Panel(float angle, int left)
        {
            DrawAngle(seconds, angle, mesh, key, lamp, flame);
            for (int y = 0; y < output.Height; y++)
            {
                int offset = y * output.Width + left;
                _ground.Colors.Slice(y * _ground.Width, _ground.Width).CopyTo(output.Colors.Slice(offset));
                _ground.Depth.Slice(y * _ground.Width, _ground.Width).CopyTo(output.Depth.Slice(offset));
            }
        }
    }

    // Reuse the shot's dressed mesh and lights. The quarter-metre marks stay fixed in world
    // space while the camera follows the average stride, so a sliding boot is easy to spot.
    private void DrawAngle(float seconds, float degrees, UiMeshGeometry mesh, Lighting3D key, Vector3 lamp, float flame)
    {
        var surface = _g.Target;
        int w = surface.Width, h = surface.Height;
        float height = Max(2.19f, 1.68f * h / w), pixels = h / height;
        float angle = degrees * PI / 180 - .034f;
        var target = _walker.TrackPosition with { Y = .886f };
        var eye = target + 5 * (Sin(angle) * X + Cos(angle) * Z) + .55f * Y;
        var camera = Camera3D.Orthographic(new(0, 0, w, h), eye, target, height);
        Vector2 PixelAt(Vector3 point)
        {
            camera.Project(point, out var p);
            return new(p.X, p.Y);
        }
        surface.Clear(C(0x101c2b));
        _g.Glow(new(.55f * w, .42f * h), new(1.18f * w, .82f * h), C(0x50728d, .69f));
        int x0 = (int)Round(4 * target.X), z0 = (int)Round(4 * target.Z);
        var origin = x0 * X * .25f + z0 * Z * .25f;
        void MarkFloor(Vector3 axis, Vector3 normal, int start)
        {
            for (int i = -12; i <= 12; i++)
            {
                var p = origin + axis * (.25f * i);
                float fade = 1 - Abs(i) / 12f;
                _g.Line(PixelAt(p - 3 * normal), PixelAt(p + 3 * normal), Max(1, pixels / 490),
                    C(0x9ac2cd, fade * ((start + i) % 4 == 0 ? .42f : .17f)));
            }
        }
        MarkFloor(X, Z, x0);
        MarkFloor(Z, X, z0);

        _g.Glow(PixelAt(lamp with { Y = 0 }), new(.66f * pixels, .083f * pixels), C(0xffaf50, Sat(.35f * flame)));
        _painter.GroundShadow(_g, mesh, camera, key, C(0x050d16, .55f),
            softness: (int)Math.Clamp(.021f * pixels, 1, 64), joints: _walker.Joints);
        foreach (var (point, size) in _contacts)
            _g.Glow(PixelAt(point with { Y = 0 }), new Vector2(1.92f, .33f) * (size * pixels),
                C(0x020708, Exp(-Max(0, point.Y) * 18)));
        _painter.Draw(_g, mesh, camera, key, seconds, joints: _walker.Joints);
        _g.Glow(PixelAt(lamp), new(.35f * pixels), C(0xff9e27, Sat(.54f * flame)));
        _g.Glow(PixelAt(lamp), new(.08f * pixels, .126f * pixels), C(0xfff2bc, Sat(.87f * flame)));
        if (_weather.ShowSkeleton) _walker.DrawSkeleton(surface, camera);
    }
}
