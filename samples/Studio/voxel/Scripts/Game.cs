using System.Numerics;
using Duxel.Core;
using Duxel.Game;
using static System.MathF;

public sealed partial class Game : GameScript
{
    private static readonly Vector3 Half = new(.32f, .9f, .32f);
    // F5 refreshes the page in a browser.
    private static readonly UiKey SaveKey = OperatingSystem.IsBrowser() ? UiKey.F8 : UiKey.F5;
    private VoxelWorld _world = null!;
    private VoxelHit? _hit;
    private Vector3 _focus, _player;
    private float _yaw, _pitch, _distance, _velocity, _seconds;
    private bool _walking, _grounded, _dragging, _moved, _blockedX, _blockedZ;
    private Vector2 _anchor, _last;
    private int _choice, _saves, _loads;
    private string _notice = "";
    private float _until;

    public override void Start()
    {
        Input.Touch.Layout = new([
            new("Jump", GameButtons.Primary, true), new("View", GameButtons.Secondary), new("Next", GameButtons.Next),
            new("Save", GameButtons.Save), new("Load", GameButtons.Load), new("Reset", GameButtons.Reset),
            .. RuleButtons
        ], camera: true);
        Input.Keys[SaveKey] = GameButtons.Save;
        Input.Keys[UiKey.F9] = GameButtons.Load;
        Input.Keys[UiKey.Z] = GameButtons.Undo;
        Input.Keys[UiKey.Y] = GameButtons.Redo;
        using var file = File.OpenRead(Path.Combine(AssetDirectory, "World.dxv"));
        _world = VoxelWorld.Load(file);
        Home();
    }

    private void Home()
    {
        _walking = _dragging = _grounded = _blockedX = _blockedZ = false;
        _velocity = 0;
        _focus = new(0, 10, 2);
        _distance = 78;
        _yaw = .37f;
        _pitch = .275f;
    }

    private void Walk()
    {
        var spawn = Document.Entities.First(n => n.Name == "Landing").Transform.Position;
        _player = spawn;
        for (int i = 0; i < 64 && _world.IntersectsBox(_player, Half); i++) _player.Y++;
        if (_world.IntersectsBox(_player, Half)) { Notice("Landing is blocked"); Home(); return; }
        _walking = true;
        _grounded = _dragging = false;
        _velocity = 0;
        _pitch = -.19f;
        _yaw = -.16f;
    }

    private Vector3 Outward => new(Sin(_yaw) * Cos(_pitch), Sin(_pitch), Cos(_yaw) * Cos(_pitch));
    private Camera3D Camera()
    {
        if (!_walking) return Camera3D.Perspective(Viewport, _focus + _distance * Outward, _focus, .78f, .1f, 650);
        Vector3 eye = _player + new Vector3(0, .69f, 0);
        return Camera3D.Perspective(Viewport, eye, eye - Outward, 1.14f, .045f, 650);
    }

    public override bool Update(GameTick tick, GameInput input)
    {
        _seconds = (float)tick.TimeSeconds;
        if (input.WasPressed(GameButtons.Load)) { Load(); return true; }
        if (!UpdateRules(input)) return true;
        if (input.WasPressed(GameButtons.Reset)) Home();
        if (input.WasPressed(GameButtons.Secondary))
        {
            if (_walking) Home(); else Walk();
        }
        if (input.WasPressed(GameButtons.Next)) _choice = (_choice + 1) % Swatches.Length;
        if (input.WasPressed(GameButtons.Previous)) _choice = (_choice + Swatches.Length - 1) % Swatches.Length;
        if (input.WasPressed(GameButtons.Save)) Save();

        if (input.DragCancelled) _dragging = false;
        else if (input.WasPressed(GameButtons.AlternatePointer))
        {
            _anchor = _last = input.Pointer;
            _dragging = true;
            _moved = false;
        }
        if (_dragging && (input.Relative || input.Inside && Vector2.DistanceSquared(input.Pointer, _anchor) > 9))
            _moved = true;
        if (_dragging && _moved && (input.Relative || input.Inside))
        {
            var delta = input.Relative ? input.PointerDelta : input.Pointer - _last;
            _last = input.Pointer;
            _yaw -= delta.X * .006f;
            _pitch = Math.Clamp(_pitch + delta.Y * .006f, _walking ? -1.43f : .04f, 1.47f);
        }
        if (!_walking) _distance = Math.Clamp(_distance * Exp(-.12f * input.Wheel), 6, 115);
        Vector3 right = new(Cos(_yaw), 0, -Sin(_yaw));
        Vector3 back = new(Sin(_yaw), 0, Cos(_yaw));
        var step = (right * input.Move.X + back * input.Move.Y) * tick.DeltaSeconds;
        if (_walking)
        {
            if (_grounded && input.WasPressed(GameButtons.Primary)) _velocity = 8.1f;
            _velocity = Max(-30, _velocity - 22 * tick.DeltaSeconds);
            var result = _world.MoveBox(_player, Half, step * 5.6f + Vector3.UnitY * (_velocity * tick.DeltaSeconds));
            _blockedX = result.HitX;
            _blockedZ = result.HitZ;
            _player = result.Center;
            _grounded = result.HitY && _velocity <= 0;
            if (result.HitY) _velocity = 0;
            if (_player.Y < -4) Walk();
        }
        else _focus = Vector3.Clamp(_focus + step * (_distance * .4f), new(-70, -4, -70), new(70, 50, 70));

        bool place = _dragging && !_moved && input.WasReleased(GameButtons.AlternatePointer);
        if (input.WasReleased(GameButtons.AlternatePointer)) _dragging = false;
        bool remove = input.WasPressed(GameButtons.Pointer);
        int swatch = SwatchAt(input.Pointer);
        if (remove && swatch >= 0) _choice = swatch;
        var point = new UiVector2(input.Pointer.X, input.Pointer.Y);
        _hit = null;
        if (input.Inside && swatch < 0 && !(_dragging && _moved) &&
            _world.Raycast(Camera().Ray(point), _walking ? 9 : 190, out var hit))
        {
            _hit = hit;
            if (remove || place && hit.Normal != default)
            {
                var cell = remove ? hit.Cell : hit.Adjacent;
                byte material = remove ? (byte)0 : (byte)(_choice + 1);
                if (Obstructed(cell, material)) Notice("Move back to place a block");
                else
                {
                    Edit(cell, material);
                }
            }
        }
        return true;
    }

    private bool Obstructed(VoxelCoord cell, byte material)
    {
        if (!_walking || material == 0) return false;
        var d = Vector3.Abs(_player - cell.Origin - new Vector3(.5f));
        return d.X < Half.X + .5f && d.Y < Half.Y + .5f && d.Z < Half.Z + .5f;
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(SaveDirectory);
            string temp = SaveFile + ".tmp";
            using (var stream = File.Create(temp)) WriteWorld(stream);
            File.Move(temp, SaveFile, true);
            _saves++;
            Notice("Island saved");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Notice("Save failed: " + e.Message); }
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(SaveFile)) { Notice(Input.Touch.Enabled ? "Save an island first" : $"Save an island first with {SaveKey}"); return; }
            using var file = File.OpenRead(SaveFile);
            var restored = VoxelWorld.Load(file);
            if (restored.Palette.Length < Swatches.Length) throw new InvalidDataException("Incomplete island palette.");
            ReadRules(file, restored);
            _world = restored;
            _hit = null;
            _dragging = false;
            if (_walking && _world.IntersectsBox(_player, Half)) Walk();
            _loads++;
            Notice("Island restored");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Notice("Load failed: " + e.Message);
        }
    }

    private void Notice(string text) { _notice = text; _until = _seconds + 2; }

    public override void Observe(IDictionary<string, double> state)
    {
        state["blocks"] = _world.BlockCount;
        state["chunks"] = _world.ChunkCount;
        state["material"] = _choice + 1;
        ObserveRules(state);
        state["playerX"] = _player.X;
        state["playerZ"] = _player.Z;
        state["verticalSpeed"] = _walking ? _velocity : 0;
        state["blockedX"] = _walking && _blockedX ? 1 : 0;
        state["blockedZ"] = _walking && _blockedZ ? 1 : 0;
        state["saves"] = _saves;
        state["loads"] = _loads;
        state["walking"] = _walking ? 1 : 0;
        state["grounded"] = _grounded ? 1 : 0;
        state["height"] = _player.Y;
        state["zoom"] = _distance;
        state["yaw"] = _yaw;
        state["hit"] = _hit?.Material ?? 0;
        if (_hit is { } h)
        {
            state["hitX"] = h.Cell.X;
            state["hitY"] = h.Cell.Y;
            state["hitZ"] = h.Cell.Z;
        }
    }
}
