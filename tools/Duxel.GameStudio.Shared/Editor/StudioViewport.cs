using System.Numerics;
using Duxel.Core;
using Duxel.Game;
using Duxel.Game.Content;

namespace Duxel.GameStudio;

public sealed partial class StudioScreen
{
    private enum Tool { Move, Rotate, Scale }
    private Tool _tool;
    private bool _snap, _grid;
    private float _zoom = 1;
    private UiVector2? _center, _pan;
    private Vector2? _drag;
    private Pose _original;
    private Matrix3x2 _toParent;
    private UiCamera2D _camera;
    private int _axis;
    private bool _scrub;
    public UiCamera2D Camera => _camera;
    public float Time => _time;

    private void Toolbar(UiRect r)
    {
        Box(r, Surface);
        float y = r.Y + 5, x = r.X + 7;
        if (r.Width < 55) return;
        if (Playing && r.Width >= 170)
        {
            Dot(x + 10, y + 15, 4, Paused ? Gold : Mint);
            Label(new(x + 22, y, r.Width - 159, 30), $"{(Paused ? "Paused" : "Game")}    /    {Game!.Controls}", Text, 13);
            if (Button(new(r.X + r.Width - 123, y, 74, 30), _muted ? "Unmute" : "Mute", selected: _muted, action: "Toggle sound",
                hint: _muted ? "Unmute  ·  M" : "Mute  ·  M"))
                ToggleSound();
        }
        else if (!Playing && r.Width >= 170)
        {
            if (Button(new(x, y, 34, 30), "", Icon.Move, _tool == Tool.Move, action: "Move", hint: "Move  ·  W")) _tool = Tool.Move;
            if (Button(new(x + 37, y, 34, 30), "", Icon.Rotate, _tool == Tool.Rotate, action: "Rotate", hint: "Rotate  ·  E")) _tool = Tool.Rotate;
            if (Button(new(x + 74, y, 34, 30), "", Icon.Scale, _tool == Tool.Scale, action: "Scale", hint: "Scale  ·  R")) _tool = Tool.Scale;
            if (r.Width >= 415)
            {
                Line(x + 117, y + 6, x + 117, y + 24, Edge);
                if (Button(new(x + 125, y, 34, 30), "", Icon.Grid, _grid, action: "Show grid")) _grid = !_grid;
                if (Button(new(x + 164, y, 51, 30), "Snap", selected: _snap)) _snap = !_snap;
                if (Button(new(r.X + r.Width - 163, y, 65, 30), $"{_zoom:P0}", action: "Reset view")) ResetCamera();
            }
            if (r.Width >= 210 && Button(new(r.X + r.Width - 87, y, 34, 30), "", Icon.Focus,
                action: "Frame selection", hint: "Frame selection  ·  F")) FrameSelection();
        }
        if (Button(new(r.X + r.Width - 45, y, 34, 30), "", Icon.Expand, _maximize, action: "Focus view",
            hint: _maximize ? "Restore panels  ·  F11" : "Focus view  ·  F11"))
            _maximize = !_maximize;
    }

    private void ResetCamera()
    {
        _zoom = 1;
        _center = _pan = null;
        _focus = WindpostGame.DefaultFocus;
        _yaw = .39f;
        _elevation = .36f;
    }

    private void FrameSelection()
    {
        if (Editor.Selection >= 0 && Game != null && Editor.Selection < Game.Transforms.Length)
        {
            if (Game is WindpostGame wind)
            {
                _focus = wind.SpatialTransforms[Editor.Selection].Translation;
                _zoom = Math.Clamp(22 / (Editor.Selected!.Size.X * Editor.Selected.Transform.Scale.X * 1.8f), .5f, 12);
                return;
            }
            var p = Game.Transforms[Editor.Selection].Translation;
            _center = new(p.X, p.Y);
            _zoom = Math.Max(_zoom, 1.75f);
        }
        else ResetCamera();
    }

    private void Scene(UiRect r)
    {
        Box(r, Base);
        if (Game is not { } initial)
        {
            Label(r, _loadError ?? _error ?? "No scene loaded", Coral, 15, UiItemHorizontalAlign.Center);
            return;
        }
        var game = initial;
        var design = game.ViewSize;
        float fit = MathF.Min(r.Width / design.X, r.Height / design.Y);
        UiCamera2D Current()
        {
            var p = Playing ? game.CameraFocus : game.Center;
            var center = !Playing && _center is { } c ? c : new UiVector2(p.X, p.Y);
            return new(r, center, fit * (Playing ? game.PlayZoom : _zoom));
        }
        _camera = Current();
        game.SetCamera(_camera);
        if (_session != null)
        {
            var pad = ScriptedCapture ? default : ReadGamepad?.Invoke() ?? default;
            GamepadConnected = pad.Connected;
            var input = _modal ? default : _input.Read(_ui, r, pad);
            if (!_ui.IsPresentationPass) return;
            if (pad.Connected)
            {
                if ((pad.Held & GameButtons.Pause) != 0 && input.WasPressed(GameButtons.Pause) && !Key(UiKey.P))
                    Pause();
                if ((pad.Held & GameButtons.Reset) != 0 && input.WasPressed(GameButtons.Reset) && !Key(UiKey.R))
                {
                    TryPlay();
                    if (_session == null) return;
                    _input.Sample(GameButtons.None, pad);
                    game = Game!;
                }
            }
            _session.Advance(_elapsed, input);
            if (_playEffects != null && !game.TryApplyEffects(_playEffects.Document))
                throw new InvalidOperationException("A play preview may only change render settings.");
            _camera = Current();
        }
        else
        {
            if (!ScriptedCapture && ReferenceEquals(game.Document, Editor.Document))
            {
                if (game is WindpostGame wind) Interact3D(r, wind);
                else Interact(r, game, fit);
            }
            if (!ReferenceEquals(_loaded, Editor.Document)) Refresh();
            if (_preview == null) return;
            game = _preview;
            _camera = Current();
        }
        if (!_ui.IsPresentationPass) return;
        game.SetCamera(_camera);
        if (!Playing && game is WindpostGame edit) edit.SetEditorView(Orbit(r));
        game.Draw(_canvas!, Playing);
        if (!Playing)
        {
            if (game is WindpostGame wind)
            {
                Overlay3D(wind);
                return;
            }
            if (_grid && game.Document.Template != "Canvas")
            {
                _canvas!.Begin(_camera);
                _canvas.Grid(_camera, 32);
                _canvas.End();
            }
            if (Editor.Selection >= 0 && Editor.Selection < game.Transforms.Length && Editor.Selected!.Visible)
                SelectionBox(game.Transforms[Editor.Selection], Editor.Selected!);
        }
        else
        {
            if (_session!.Finished || Paused)
            {
                Box(r, new(6, 15, 30, 146));
                var mid = r.Y + r.Height * .5f;
                Label(new(r.X, mid - 42, r.Width, 46), Paused ? "Paused" : game.Objective,
                    game.Lost ? Coral : Mint, 29, UiItemHorizontalAlign.Center);
                Label(new(r.X, mid + 8, r.Width, 28), Paused ? "Press P to resume" : "Press R to play again", Text, 16, UiItemHorizontalAlign.Center);
            }
            else
            {
                var badge = new UiRect(r.X + 14, r.Y + 14, Math.Min(r.Width - 28, game is WindpostGame ? 236 : 290), 35);
                Box(badge, new(13, 22, 36, 220), 8);
                Dot(badge.X + 16, badge.Y + 17, 4, Gold);
                Label(new(badge.X + 30, badge.Y, badge.Width - 36, badge.Height), game.Objective, Text, 15);
                if (_playerOnly)
                {
                    var help = new UiRect(r.X + 14, r.Y + r.Height - 44, Math.Min(630, r.Width - 28), 30);
                    Box(help, new(13, 22, 36, 203), 6);
                    Label(help, game.Controls + "    P   Pause    R   Restart    Esc   Exit", Text, 13, UiItemHorizontalAlign.Center);
                }
            }
        }
    }

    private void Interact(UiRect r, StudioGame game, float fit)
    {
        bool over = Over(r);
        if (over && _ui.GetMouseWheel() is var wheel && wheel != 0 && !Editor.InGesture)
        {
            _zoom = Math.Clamp(_zoom * MathF.Pow(1.16f, wheel), .25f, 12);
            _camera = _camera.WithZoomAt(_mouse, fit * _zoom);
            _center = _camera.Center;
        }
        if (over && _ui.IsMouseClicked(1)) _pan = _mouse;
        if (!_ui.IsMouseDown(1)) _pan = null;
        if (_pan is { } pan)
        {
            _ui.SetMouseCursor(UiMouseCursor.ResizeAll);
            _center = _camera.PanByScreenDelta(new(_mouse.X - pan.X, _mouse.Y - pan.Y)).Center;
            _pan = _mouse;
            return;
        }

        var world = _camera.ScreenToWorld(_mouse);
        var point = new Vector2(world.X, world.Y);
        if (over && _click)
        {
            _axis = 0;
            int pick = game.Pick(_mouse);
            if (_tool == Tool.Move && Editor.Selection >= 0)
            {
                var pos = game.Transforms[Editor.Selection].Translation;
                var delta = (point - pos) * _camera.Zoom;
                if (Math.Abs(delta.Y) < 7 && delta.X is > 10 and < 56) _axis = 1;
                if (Math.Abs(delta.X) < 7 && delta.Y is < -10 and > -56) _axis = 2;
                if (_axis != 0) pick = Editor.Selection;
            }
            if (_tool != Tool.Move && pick < 0 && Editor.Selection >= 0) pick = Editor.Selection;
            Editor.Select(pick);
            Reveal();
            if (pick >= 0)
            {
                _animate = false;
                _original = Editor.Selected!.Sample(_time);
                int parent = game.Parents[pick];
                if (!Matrix3x2.Invert(parent < 0 ? Matrix3x2.Identity : game.Transforms[parent], out _toParent)) return;
                _drag = Vector2.Transform(point, _toParent);
                Editor.BeginGesture();
            }
        }
        if (_drag is not { } origin) return;
        if (!_down && !_ui.IsMouseReleased(0)) { EndDrag(); return; }
        var local = Vector2.Transform(point, _toParent);
        var diff = local - origin;
        var center = new Vector2(_original.Position.X, _original.Position.Y);
        float Quantize(float v, float step) => _snap ? MathF.Round(v / step) * step : v;
        var pose = _original;
        if (_tool == Tool.Move)
        {
            var position = _original.Position;
            if (_axis != 2) position.X = Quantize(position.X + diff.X, 8);
            if (_axis != 1) position.Y = Quantize(position.Y + diff.Y, 8);
            if (game is CityGame && CityGame.IsBuilding(Editor.Selected!.Kind))
                position = new Vector3(Lot.At(new(position.X, position.Y)).Center, position.Z);
            pose = pose with { Position = position };
        }
        else if (_tool == Tool.Rotate)
        {
            float a = MathF.Atan2(local.Y - center.Y, local.X - center.X);
            float b = MathF.Atan2(origin.Y - center.Y, origin.X - center.X);
            var rotation = pose.Rotation;
            rotation.Z = Quantize(rotation.Z + (a - b) * 180 / MathF.PI, 15);
            pose = pose with { Rotation = rotation };
        }
        else
        {
            float scale = Math.Clamp(Quantize(MathF.Exp((diff.X - diff.Y) * .008f), .1f), .05f, 20);
            pose = pose with { Scale = pose.Scale * new Vector3(scale, scale, 1) };
        }
        if (pose != _original || Editor.Selected!.Sample(_time) != pose) ChangePose(pose);
        if (!_down) EndDrag();
    }

    private void EndDrag(bool cancel = false)
    {
        _drag = null;
        _spatialDrag = null;
        _field = null;
        _effectDrag = null;
        _playEffects?.EndGesture(cancel);
        Editor.EndGesture(cancel);
    }

    private void SelectionBox(Matrix3x2 m, SceneNode node)
    {
        UiVector2 Point(float a, float b)
        {
            var p = Vector2.Transform(new(node.Size.X * a, node.Size.Y * b), m);
            return _camera.WorldToScreen(new(p.X, p.Y));
        }
        var a = Point(-.5f, -.5f); var b = Point(.5f, -.5f);
        var c = Point(.5f, .5f); var d = Point(-.5f, .5f);
        _draw.AddQuad(a, b, c, d, Base, 3);
        _draw.AddQuad(a, b, c, d, Mint, 1.5f);
        void Corner(UiVector2 p) => Box(new(p.X - 3, p.Y - 3, 6, 6), Mint);
        Corner(a); Corner(b); Corner(c); Corner(d);
        var q = Point(0, 0);
        if (node.Collider is { } collider && Editor.Document.Template == "Marble")
        {
            if (MarbleGame.RoundCollider(node.Kind))
            {
                float diameter = MathF.Min(new Vector2(m.M11, m.M12).Length() * collider.X,
                    new Vector2(m.M21, m.M22).Length() * collider.Y);
                _draw.AddCircle(q, diameter * .5f * _camera.Zoom, Gold, 48, 1.5f);
            }
            else
            {
                var half = .5f * collider / node.Size;
                _draw.AddQuad(Point(-half.X, -half.Y), Point(half.X, -half.Y),
                    Point(half.X, half.Y), Point(-half.X, half.Y), Gold, 1);
            }
        }
        if (_tool == Tool.Move)
        {
            Line(q.X, q.Y, q.X + 46, q.Y, Coral, 2);
            _draw.AddTriangleFilled(new(q.X + 53, q.Y), new(q.X + 44, q.Y - 5), new(q.X + 44, q.Y + 5), Coral);
            Line(q.X, q.Y, q.X, q.Y - 46, Mint, 2);
            _draw.AddTriangleFilled(new(q.X, q.Y - 53), new(q.X - 5, q.Y - 44), new(q.X + 5, q.Y - 44), Mint);
            Dot(q.X, q.Y, 4, Text);
        }
        else if (_tool == Tool.Rotate) _draw.AddCircle(q, 50, Gold, 48, 2);
    }
}
