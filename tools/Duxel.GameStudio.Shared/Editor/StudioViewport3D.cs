using System.Numerics;
using Duxel.Core;
using Duxel.Game;
using Duxel.Game.Content;

namespace Duxel.GameStudio;

public sealed partial class StudioScreen
{
    private Vector3 _focus = WindpostGame.DefaultFocus;
    private float _yaw = .39f, _elevation = .36f;
    private SpatialDrag? _spatialDrag;
    private readonly record struct SpatialDrag(Vector2 Start, Vector3 Origin, Vector3 Axis, Vector2 ProjectedAxis,
        Matrix4x4 InverseParent, Plane Ground, Vector3 Hit);

    private Camera3D Orbit(UiRect r) => WindpostGame.Orbit(r, _focus, _yaw, _elevation, _zoom);
    private static Vector2 XY(UiVector2 p) => new(p.X, p.Y);

    private static Vector2 Direction(Camera3D camera, Vector3 origin, Vector3 axis)
    {
        camera.Project(origin, out var a);
        camera.Project(origin + axis * .1f, out var b);
        return (XY(b) - XY(a)) * 10;
    }

    private void Interact3D(UiRect area, WindpostGame game)
    {
        bool over = Over(area);
        if (over && !Editor.InGesture && _ui.GetMouseWheel() is var wheel && wheel != 0)
            _zoom = Math.Clamp(_zoom * MathF.Pow(1.16f, wheel), .1f, 30);
        if (over && !Editor.InGesture && _ui.IsMouseClicked(1)) _pan = _mouse;
        if (!_ui.IsMouseDown(1)) _pan = null;
        if (_pan is { } pan)
        {
            _ui.SetMouseCursor(UiMouseCursor.ResizeAll);
            var d = XY(_mouse) - XY(pan);
            if ((_ui.GetKeyModifiers() & KeyModifiers.Shift) != 0)
            {
                var toEye = Vector3.Normalize(Orbit(area).Eye - _focus);
                var right = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, toEye));
                var up = Vector3.Cross(toEye, right);
                _focus += (up * d.Y - right * d.X) * (22.63f / (_zoom * area.Height));
            }
            else
            {
                _yaw -= d.X * .008f;
                _elevation = Math.Clamp(_elevation + d.Y * .008f, .06f, 1.53f);
            }
            _pan = _mouse;
            return;
        }
        var view = Orbit(area);
        game.SetEditorView(view);
        if (over && _click && !Editor.InGesture)
        {
            int pick = game.Pick(_mouse);
            Vector3 axis = default;
            Vector2 projected = default;
            if (_tool == Tool.Move && Editor.Selection is var selection && selection >= 0 &&
                selection < game.SpatialTransforms.Length && Editor.Selected!.Visible)
            {
                var pivot = game.SpatialTransforms[selection].Translation;
                if (view.Project(pivot, out var point))
                {
                    Vector2 delta = XY(_mouse) - XY(point);
                    for (int i = 0; i < 3; i++)
                    {
                        Vector3 candidate = Vector3.Zero;
                        candidate[i] = 1;
                        var d = Direction(view, pivot, candidate);
                        if (d.LengthSquared() < 1e-4f) continue;
                        var unit = Vector2.Normalize(d);
                        float along = Vector2.Dot(delta, unit);
                        if (along is > 9 and < 63 && (delta - unit * along).Length() <= 7)
                        {
                            pick = selection;
                            axis = candidate;
                            projected = d;
                            break;
                        }
                    }
                }
            }
            if (pick < 0 && _tool != Tool.Move) pick = Editor.Selection;
            Editor.Select(pick);
            Reveal();
            if (pick < 0) return;
            _animate = false;
            _original = Editor.Selected!.Sample(_time);
            int parent = game.Parents[pick];
            if (!Matrix4x4.Invert(parent < 0 ? Matrix4x4.Identity : game.SpatialTransforms[parent], out var inverse)) return;
            var position = game.SpatialTransforms[pick].Translation;
            var plane = new Plane(Vector3.UnitY, -position.Y);
            if (!view.Ray(_mouse).Intersect(plane, out var hit) && _tool == Tool.Move && axis == default) return;
            _spatialDrag = new(XY(_mouse), position, axis, projected, inverse, plane, hit);
            Editor.BeginGesture();
        }
        if (_spatialDrag is not { } drag) return;
        if (!_down && !_ui.IsMouseReleased(0)) { EndDrag(); return; }
        var offset = XY(_mouse) - drag.Start;
        float Snap(float x, float step) => _snap ? MathF.Round(x / step) * step : x;
        var pose = _original;
        if (_tool == Tool.Move)
        {
            var position = drag.Origin;
            if (drag.Axis != default)
            {
                float amount = Vector2.Dot(offset, drag.ProjectedAxis) / drag.ProjectedAxis.LengthSquared();
                position += drag.Axis * Snap(amount, .25f);
            }
            else if (view.Ray(_mouse).Intersect(drag.Ground, out var current))
            {
                var delta = current - drag.Hit;
                position += new Vector3(Snap(delta.X, .25f), 0, Snap(delta.Z, .25f));
            }
            pose = pose with { Position = Vector3.Transform(position, drag.InverseParent) };
        }
        else if (_tool == Tool.Rotate)
        {
            var axis = Editor.Selected!.Kind == "Ring" ? Vector3.UnitZ : Vector3.UnitY;
            pose = pose with { Rotation = _original.Rotation + axis * Snap(offset.X * .72f, 15) };
        }
        else
        {
            float factor = Math.Clamp(Snap(MathF.Exp((offset.X - offset.Y) * .008f), .1f), .05f, 20);
            pose = pose with { Scale = Vector3.Clamp(_original.Scale * factor, new(.01f), new(100)) };
        }
        if (offset.LengthSquared() > 1 || Editor.Selected!.Sample(_time) != _original) ChangePose(pose);
        if (!_down) EndDrag();
    }

    private void Overlay3D(WindpostGame game)
    {
        var view = game.EditorView;
        if (_grid)
        {
            for (int i = -20; i <= 20; i++)
            {
                var color = new UiColor(50, 86, 131, i == 0 ? (byte)153 : (byte)65);
                for (int j = -20; j < 20; j++)
                {
                    void Edge(Vector3 a, Vector3 b)
                    {
                        if (view.Project(_focus + a, out var p) && view.Project(_focus + b, out var q))
                            _draw.AddLine(p, q, color);
                    }
                    Edge(new(i, 0, j), new(i, 0, j + 1));
                    Edge(new(j, 0, i), new(j + 1, 0, i));
                }
            }
        }
        int index = Editor.Selection;
        if (index < 0 || index >= game.SpatialTransforms.Length || !Editor.Selected!.Visible) return;
        var position = game.SpatialTransforms[index].Translation;
        if (!view.Project(position, out var p)) return;
        _draw.AddCircle(p, 7, Base, 24, 4);
        _draw.AddCircle(p, 7, Text, 24, 1.6f);
        if (_tool != Tool.Move)
        {
            _draw.AddCircle(p, 45, _tool == Tool.Rotate ? Mint : Gold, 48, 2);
            return;
        }
        void Axis(Vector3 axis, UiColor color)
        {
            var d = Direction(view, position, axis);
            if (d.LengthSquared() < 1e-4f) return;
            d = Vector2.Normalize(d);
            UiVector2 Tip(float distance, float side = 0) =>
                new(p.X + distance * d.X - side * d.Y, p.Y + distance * d.Y + side * d.X);
            _draw.AddLine(Tip(8), Tip(51), Base, 4.5f);
            _draw.AddLine(Tip(8), Tip(51), color, 2.5f);
            _draw.AddTriangleFilled(Tip(60), Tip(49, 5), Tip(49, -5), color);
        }
        Axis(Vector3.UnitX, Coral);
        Axis(Vector3.UnitY, Mint);
        Axis(Vector3.UnitZ, Blue);
    }
}
