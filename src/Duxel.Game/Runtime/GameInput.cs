using System.Numerics;
using Duxel.Core;

namespace Duxel.Game;

[Flags]
public enum GameButtons : uint
{
    None = 0, Primary = 1, Secondary = 2, Pause = 4, Reset = 8,
    Left = 16, Right = 32, Up = 64, Down = 128, Pointer = 256, AlternatePointer = 512,
    Previous = 1024, Next = 2048, Save = 4096, Load = 8192, Undo = 16384, Redo = 32768
}

/// <summary>A snapshot of logical actions. Pointer and movement use positive Y down.</summary>
public readonly record struct GameInput(
    Vector2 Move = default, Vector2 Pointer = default, GameButtons Held = default,
    GameButtons Pressed = default, GameButtons Released = default, float Wheel = 0, bool Inside = false)
{
    /// <summary>Unaccelerated device motion while the right button owns a relative drag.</summary>
    public Vector2 PointerDelta { get; init; }
    public bool Relative { get; init; }
    public bool DragCancelled { get; init; }

    public bool IsDown(GameButtons button) => (Held & button) != 0;
    public bool WasPressed(GameButtons button) => (Pressed & button) != 0;
    public bool WasReleased(GameButtons button) => (Released & button) != 0;

    // Hold the first press position and both edges until a simulation tick can consume them.
    internal GameInput Then(GameInput next)
    {
        bool pointer = WasPressed(GameButtons.Pointer | GameButtons.AlternatePointer);
        return next with
        {
            Pressed = Pressed | next.Pressed, Released = Released | next.Released, Wheel = Wheel + next.Wheel,
            PointerDelta = PointerDelta + next.PointerDelta,
            Relative = Relative || next.Relative, DragCancelled = DragCancelled || next.DragCancelled,
            Pointer = pointer ? Pointer : next.Pointer, Inside = pointer ? Inside : next.Inside,
            Move = next.Move == default && WasPressed(GameButtons.Left | GameButtons.Right | GameButtons.Up | GameButtons.Down)
                ? Move : next.Move
        };
    }
}

public readonly record struct GamepadState(Vector2 Stick, GameButtons Held, bool Connected = true);

/// <summary>One instance per player. Key bindings can be replaced without changing game code.</summary>
public sealed class GameInputMap
{
    private GameButtons _last;
    private GameInput _batch;
    /// <summary>Set Enabled for right-button camera drag. Studio binds this to the game window.</summary>
    public UiRelativePointer RightDrag { get; } = new();
    /// <summary>Optional touch overlay. A host enables it when it can track independent contacts.</summary>
    public GameTouchControls Touch { get; } = new();
    public Dictionary<UiKey, GameButtons> Keys { get; } = new()
    {
        [UiKey.LeftArrow] = GameButtons.Left, [UiKey.A] = GameButtons.Left,
        [UiKey.RightArrow] = GameButtons.Right, [UiKey.D] = GameButtons.Right,
        [UiKey.UpArrow] = GameButtons.Up, [UiKey.W] = GameButtons.Up,
        [UiKey.DownArrow] = GameButtons.Down, [UiKey.S] = GameButtons.Down,
        [UiKey.Space] = GameButtons.Primary, [UiKey.Enter] = GameButtons.Primary,
        [UiKey.X] = GameButtons.Secondary, [UiKey.P] = GameButtons.Pause,
        [UiKey.R] = GameButtons.Reset, [UiKey.Q] = GameButtons.Previous, [UiKey.E] = GameButtons.Next
    };

    /// <summary>Call on each input and presentation pass. Advance the game once with the final presentation sample.</summary>
    public GameInput Read(UiImmediateContext ui, UiRect viewport, GamepadState pad = default)
    {
        Touch.DefaultCamera = RightDrag.Enabled;
        var held = GameButtons.None;
        var tapped = GameButtons.None;
        foreach (var (key, action) in Keys)
        {
            if (ui.IsKeyDown(key)) held |= action;
            if (ui.IsKeyPressed(key, false)) tapped |= action;
        }
        var pos = ui.GetMousePos();
        var local = new Vector2(pos.X - viewport.X, pos.Y - viewport.Y);
        var inside = local.X >= 0 && local.X < viewport.Width && local.Y >= 0 && local.Y < viewport.Height;
        if (inside)
        {
            if (ui.IsMouseDown(0)) held |= GameButtons.Pointer;
            if (ui.IsMouseDown(1)) held |= GameButtons.AlternatePointer;
            if (ui.IsMouseClicked(0)) tapped |= GameButtons.Pointer;
            if (ui.IsMouseClicked(1)) tapped |= GameButtons.AlternatePointer;
        }
        var input = Sample(held, pad, tapped);
        if (!input.Inside) input = input with { Pointer = local, Inside = inside };
        if (inside) input = input with { Wheel = input.Wheel + ui.GetMouseWheel() };
        if (ui.IsPresentationPass)
        {
            var delta = RightDrag.Read(out bool cancelled);
            input = input with { PointerDelta = input.PointerDelta + new Vector2(delta.X, delta.Y),
                DragCancelled = input.DragCancelled || cancelled,
                Relative = input.Relative || RightDrag.Captured || delta.X != 0 || delta.Y != 0 };
        }
        var combined = _batch.Then(input);
        _batch = ui.IsPresentationPass ? default : combined;
        return combined;
    }

    public GameInput Sample(GameButtons buttons, GamepadState pad = default, GameButtons taps = default)
    {
        var touch = Touch.Read();
        buttons |= touch.Held;
        taps |= touch.Pressed;
        if (pad.Connected) buttons |= pad.Held;
        int Axis(GameButtons positive, GameButtons negative)
            => ((buttons & positive) != 0 ? 1 : 0) - ((buttons & negative) != 0 ? 1 : 0);
        var move = new Vector2(Axis(GameButtons.Right, GameButtons.Left), Axis(GameButtons.Down, GameButtons.Up));
        if (move == Vector2.Zero) move = touch.Move;
        if (move == Vector2.Zero && pad.Connected) move = pad.Stick;
        if (move.LengthSquared() > 1) move = Vector2.Normalize(move);
        // Preserve a press/release pair delivered between two frames. Holding one binding
        // while pressing another for the same action must not trigger that action twice.
        var input = touch with { Move = move, Held = buttons, Pressed = (buttons | taps) & ~_last,
            Released = (_last | taps) & ~buttons };
        _last = buttons;
        return input;
    }

    public void Reset() { _last = default; _batch = default; Touch.Cancel(); }
}
