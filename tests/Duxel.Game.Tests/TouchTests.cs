using Duxel.Game;
using System.Numerics;
using static Duxel.Game.GameTouchPhase;

internal static partial class Program
{
    private static void TouchTests()
    {
        var input = new GameInputMap();
        var pad = input.Touch;
        bool Send(int id, GameTouchPhase phase, float x, float y, double ms = 0) =>
            pad.ContactPoint(id, phase, new(x, y), ms);
        pad.Resize(new(0, 0, 390, 844));
        Check(!Send(1, Down, 70, 767), "Touch controls are opt-in on desktop");
        pad.Enable();
        pad.Layout = new([new("Jump", GameButtons.Primary, true), new("Chat", GameButtons.Secondary),
            new("Visit", GameButtons.Next), new("Save", GameButtons.Save)], camera: true, sprint: GameButtons.Pause);
        Check(Send(1, Down, 70, 767) && Send(2, Down, 184, 390) && Send(3, Down, 346, 793),
            "Stick, camera and action capture three simultaneous fingers");
        Send(1, Move, 70, 705);
        Send(2, Move, 209, 386);
        var first = input.Sample(0);
        Check(first.Move.Y < -.99f && first.IsDown(GameButtons.Pause) && first.WasPressed(GameButtons.Primary)
            && first.Relative && first.PointerDelta == new Vector2(25, -4), "Sprint, turn and jump together");
        var held = input.Sample(0);
        Check(held.IsDown(GameButtons.Primary) && held.Pressed == 0 && held.PointerDelta == default,
            "A held action and camera delta have different lifetimes");
        Send(3, Up, 346, 793);
        Check(!input.Sample(GameButtons.Primary).WasReleased(GameButtons.Primary),
            "A held keyboard binding survives a touch release");
        Send(1, Cancel, 0, 0);
        Send(2, Cancel, 0, 0);
        var cancel = input.Sample(0);
        Check(cancel.Move == default && cancel.Held == 0 && cancel.DragCancelled && !cancel.Inside &&
            cancel.WasReleased(GameButtons.AlternatePointer), "Cancelled drag cannot edit the world");
        Send(4, Down, 125, 400);
        Send(4, Up, 129, 404, 90);
        var tap = input.Sample(0);
        Check(tap.Inside && tap.Pointer == new Vector2(125, 400) && tap.WasPressed(GameButtons.Pointer) &&
            tap.WasReleased(GameButtons.Pointer), "Preserve the location and both edges of a quick tap");
        Send(5, Down, 125, 400);
        Send(5, Up, 125, 400, 550);
        var hold = input.Sample(0);
        Check(hold.WasPressed(GameButtons.AlternatePointer) && hold.WasReleased(GameButtons.AlternatePointer)
            && !hold.Relative, "A long press activates the secondary pointer exactly once");
        Send(6, Down, 120, 300);
        Send(6, Move, 150, 300);
        Send(6, Up, 120, 300);
        var loop = input.Sample(0);
        Check(loop.Pressed == 0 && loop.DragCancelled, "A round trip between frames is not a click");
        Send(6, Down, 120, 300);
        Send(6, Move, 150, 300);
        Send(7, Down, 240, 300);
        Send(7, Move, 320, 300);
        Send(6, Up, 150, 300);
        Send(7, Up, 320, 300);
        var zoom = input.Sample(0);
        Check(zoom.DragCancelled && zoom.Wheel > 0 && zoom.Pressed == 0 && zoom.PointerDelta == default,
            "A pinch replaces a pending drag without placing a block");
        Send(8, Down, 274, 724);
        Send(8, Up, 274, 724);
        Check(pad.MenuOpen && input.Sample(0).Pressed == 0, "Opening the tray consumes the touch");
        Send(9, Down, 80, 422);
        Send(9, Up, 80, 422);
        Check(input.Sample(0).WasPressed(GameButtons.Save) && !pad.MenuOpen, "Tray actions use game bindings");
        Send(10, Down, 274, 793);
        Send(10, Up, 196, 480);
        Check(input.Sample(0).Pressed == 0, "Dragging away cancels a release button");
        Send(11, Down, 70, 726);
        Send(12, Down, 345, 793);
        pad.Resize(new(0, 0, 844, 390));
        var rotated = input.Sample(0);
        Check(rotated.Held == 0 && rotated.Pressed == 0 && rotated.Move == default && !Send(12, Up, 345, 793),
            "Rotation cancels captured buttons and clears movement");
        pad.Layout = GameTouchLayout.Direct;
        Check(!Send(13, Down, 40, 315), "Direct layout lets menus and text fields handle touch");
        pad.Layout = new([new("Send", GameButtons.Primary), new("Back", GameButtons.Secondary)], movement: false);
        Check(!Send(14, Down, 119, 270) && Send(15, Down, 790, 349), "Bar leaves the rest of the screen available");
        pad.Cancel();
        Check(!Send(15, Up, 790, 349) && input.Sample(0).Pressed == 0, "Focus loss cancels pending actions");
        Throws<ArgumentException>(() => new GameTouchLayout([new("A", 0)]), "Reject a button without an action");
    }
}
