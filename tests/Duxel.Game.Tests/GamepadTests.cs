using System.Numerics;
using Duxel.Game;

internal static partial class Program
{
    private static void GamepadTests()
    {
        Check(GamepadDevice.FilterStick(new(.1f, .15f)) == Vector2.Zero, "radial gamepad dead zone");
        Check(Math.Abs(GamepadDevice.FilterStick(new(.6f, 0), .2f).X - .5f) < .0001f, "analog magnitude");
        Check(Math.Abs(GamepadDevice.FilterStick(Vector2.One).Length() - 1) < .0001f, "clamp diagonals");
        var map = new GameInputMap();
        var pad = new GamepadState(new(.4f, .5f), GameButtons.Primary);
        var down = map.Sample(default, pad);
        Check(down.Move == pad.Stick && down.WasPressed(GameButtons.Primary), "stick and action binding");
        var held = map.Sample(GameButtons.Left, pad);
        Check(held.Move == -Vector2.UnitX && !held.WasPressed(GameButtons.Primary), "keyboard takes priority without repeating the press");
        Check(map.Sample(0).WasReleased(GameButtons.Primary), "unplug releases held actions");
        Throws<ArgumentOutOfRangeException>(() => new GamepadDevice(4), "reject invalid player slot");
        var device = new GamepadDevice();
        var state = device.Poll();
        Console.WriteLine($"Native gamepad slot 0 connected={state.Connected}");
        Check(state.Connected || state == default, "poll native gamepad slot or return disconnected state");
        device.Dispose();
        Throws<ObjectDisposedException>(() => device.Poll(), "dispose controller");
    }
}
