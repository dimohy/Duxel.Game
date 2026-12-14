using System.Numerics;
using Duxel.Core;
using Duxel.Game;
using static System.MathF;

public sealed partial class Game : GameScript
{
    private readonly record struct Change(VoxelCoord Cell, byte Before, byte After);
    private readonly Stack<Change> _undo = [], _redo = [];
    private static readonly Vector3 Half = new(.32f, .9f, .32f);
    private VoxelWorld _world = null!;
    private VoxelHit? _hit;
    private Vector3 _focus, _player;
    private float _yaw, _pitch, _distance, _velocity, _seconds;
    private bool _walking, _grounded, _dragging, _moved;
    private Vector2 _anchor, _last;
    private int _choice, _saves, _loads;
    private string _notice = "";
    private float _until;
    private string SaveFile => Path.Combine(SaveDirectory, "Harbor.dxv");

    public override void Start()
    {
        Input.Keys[UiKey.F5] = GameButtons.Save;
        Input.Keys[UiKey.F9] = GameButtons.Load;
        Input.Keys[UiKey.Z] = GameButtons.Undo;
        Input.Keys[UiKey.Y] = GameButtons.Redo;
        using var file = File.OpenRead(Path.Combine(AssetDirectory, "World.dxv"));
        _world = VoxelWorld.Load(file);
        Home();
    }

    private void Home()
    {
        _walking = _dragging = false;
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
        if (input.WasPressed(GameButtons.Reset)) Home();
        if (input.WasPressed(GameButtons.Secondary))
        {
            if (_walking) Home(); else Walk();
        }
        if (input.WasPressed(GameButtons.Next)) _choice = (_choice + 1) % Swatches.Length;
        if (input.WasPressed(GameButtons.Previous)) _choice = (_choice + Swatches.Length - 1) % Swatches.Length;
        if (input.WasPressed(GameButtons.Undo)) History(_undo, _redo, true);
        if (input.WasPressed(GameButtons.Redo)) History(_redo, _undo, false);
        if (input.WasPressed(GameButtons.Save)) Save();
        if (input.WasPressed(GameButtons.Load)) Load();

        if (input.WasPressed(GameButtons.AlternatePointer))
        {
            _anchor = _last = input.Pointer;
            _dragging = true;
            _moved = false;
        }
        if (_dragging && input.Inside && Vector2.DistanceSquared(input.Pointer, _anchor) > 9) _moved = true;
        if (_dragging && _moved && input.Inside)
        {
            var delta = input.Pointer - _last;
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
                    var change = new Change(cell, _world[cell], material);
                    if (_world.Set(cell, material))
                    {
                        _undo.Push(change);
                        _redo.Clear();
                        _hit = null;
                    }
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

    private void History(Stack<Change> from, Stack<Change> to, bool undo)
    {
        if (!from.TryPeek(out var change)) return;
        byte value = undo ? change.Before : change.After;
        if (Obstructed(change.Cell, value)) { Notice("Step aside to restore this block"); return; }
        _world[change.Cell] = value;
        to.Push(from.Pop());
        Notice(undo ? "Edit undone" : "Edit restored");
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(SaveDirectory);
            string temp = SaveFile + ".tmp";
            using (var stream = File.Create(temp)) _world.Save(stream);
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
            if (!File.Exists(SaveFile)) { Notice("Save an island first with F5"); return; }
            using var file = File.OpenRead(SaveFile);
            var restored = VoxelWorld.Load(file);
            if (restored.Palette.Length < Swatches.Length) throw new InvalidDataException("Incomplete island palette.");
            _world = restored;
            _undo.Clear();
            _redo.Clear();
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
        state["edits"] = _undo.Count;
        state["saves"] = _saves;
        state["loads"] = _loads;
        state["walking"] = _walking ? 1 : 0;
        state["grounded"] = _grounded ? 1 : 0;
        state["height"] = _player.Y;
        state["zoom"] = _distance;
        state["hit"] = _hit?.Material ?? 0;
        if (_hit is { } h)
        {
            state["hitX"] = h.Cell.X;
            state["hitY"] = h.Cell.Y;
            state["hitZ"] = h.Cell.Z;
        }
    }
}
