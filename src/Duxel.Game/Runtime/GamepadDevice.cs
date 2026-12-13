using System.Numerics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Duxel.Game;

/// <summary>Left stick and common buttons on one XInput (Windows) or joydev (Linux) device.</summary>
public sealed partial class GamepadDevice : IDisposable
{
    private const long RetryMilliseconds = 1000;
    private readonly int _player;
    private readonly string _path;
    private long _retry;
    private SafeFileHandle? _device;
    private bool _disposed;
    private short _x, _y;
    private uint _buttons;
    private GameButtons _hat;
    private readonly float _deadZone;

    public GamepadDevice(int player = 0, float deadZone = .22f)
    {
        if ((uint)player > 3) throw new ArgumentOutOfRangeException(nameof(player));
        if (deadZone is < 0 or >= 1 || !float.IsFinite(deadZone)) throw new ArgumentOutOfRangeException(nameof(deadZone));
        _player = player;
        _path = "/dev/input/js" + player;
        _deadZone = deadZone;
    }

    /// <summary>On Linux button numbers vary by device. Change the mapping before polling.</summary>
    public IDictionary<byte, GameButtons> LinuxButtons { get; } = new Dictionary<byte, GameButtons>
    {
        [0] = GameButtons.Primary, [1] = GameButtons.Secondary, [4] = GameButtons.Previous,
        [5] = GameButtons.Next, [6] = GameButtons.Reset, [7] = GameButtons.Pause
    };

    public GamepadState Poll()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (Environment.TickCount64 < _retry) return default;
        if (OperatingSystem.IsWindows())
        {
            uint code = GetState((uint)_player, out var state);
            if (code == 0)
                return new(FilterStick(new(state.X / 32767f, -state.Y / 32767f), _deadZone), DecodeXInput(state.Buttons));
            if (code != 1167) throw new IOException($"XInputGetState returned {code}.");
        }
        else if (OperatingSystem.IsLinux())
        {
            if (_device == null)
            {
                const int nonBlock = 0x800, closeOnExec = 0x80000;
                int fd = Open(_path, nonBlock | closeOnExec);
                if (fd >= 0) _device = new SafeFileHandle(fd, ownsHandle: true);
                else if (Marshal.GetLastPInvokeError() is not (2 or 19 or 13))
                    throw new IOException($"Cannot open {_path} (errno {Marshal.GetLastPInvokeError()}).");
            }
            if (_device != null)
            {
                for (int count = 0; count < 256; count++)
                {
                    nint bytes = Read(_device, out var e, 8);
                    if (bytes == 8) { Apply(e); continue; }
                    int errno = Marshal.GetLastPInvokeError();
                    if (bytes == -1 && errno == 4) continue;
                    if (bytes == -1 && errno == 11) break;
                    Disconnect();
                    if (bytes != 0 && errno is not (5 or 19)) throw new IOException($"Cannot read {_path} (errno {errno}).");
                    break;
                }
                if (_device != null)
                {
                    var actions = _hat;
                    for (byte i = 0; i < 32; ++i)
                        if ((_buttons & (1u << i)) != 0 && LinuxButtons.TryGetValue(i, out var action)) actions |= action;
                    return new(FilterStick(new(_x / 32767f, _y / 32767f), _deadZone), actions);
                }
            }
        }
        _retry = Environment.TickCount64 + RetryMilliseconds;
        return default;
    }

    /// <summary>Apply a radial dead zone and preserve analog magnitude up to the unit circle.</summary>
    public static Vector2 FilterStick(Vector2 value, float deadZone = .22f)
    {
        if (!float.IsFinite(deadZone) || deadZone is < 0 or >= 1) throw new ArgumentOutOfRangeException(nameof(deadZone));
        float length = value.Length();
        if (!float.IsFinite(length)) throw new ArgumentOutOfRangeException(nameof(value));
        if (length <= deadZone) return Vector2.Zero;
        float scale = (Math.Min(length, 1) - deadZone) / (1 - deadZone);
        return value * (scale / length);
    }

    private static GameButtons DecodeXInput(ushort bits)
    {
        GameButtons Map(int mask, GameButtons button) => (bits & mask) == 0 ? 0 : button;
        return Map(0x01, GameButtons.Up) | Map(0x02, GameButtons.Down) |
            Map(0x04, GameButtons.Left) | Map(0x08, GameButtons.Right) |
            Map(0x10, GameButtons.Pause) | Map(0x20, GameButtons.Reset) |
            Map(0x100, GameButtons.Previous) | Map(0x200, GameButtons.Next) |
            Map(0x1000, GameButtons.Primary) | Map(0x2000, GameButtons.Secondary);
    }

    private void Apply(JoystickEvent e)
    {
        switch (e.Type & 0x7f)
        {
            case 1 when e.Number < 32:
                if (e.Value != 0) _buttons |= 1u << e.Number;
                else _buttons &= ~(1u << e.Number);
                break;
            case 2:
                switch (e.Number)
                {
                    case 0: _x = e.Value; break;
                    case 1: _y = e.Value; break;
                    case 6: _hat = Hat(_hat, e.Value, GameButtons.Left, GameButtons.Right); break;
                    case 7: _hat = Hat(_hat, e.Value, GameButtons.Up, GameButtons.Down); break;
                }
                break;
        }
    }

    private static GameButtons Hat(GameButtons held, int value, GameButtons minus, GameButtons plus) =>
        (held & ~(minus | plus)) | (value < 0 ? minus : value > 0 ? plus : 0);

    private void Disconnect()
    {
        _device?.Dispose();
        _device = null;
        _buttons = 0;
        _hat = 0;
        _x = _y = 0;
    }

    public void Dispose()
    {
        Disconnect();
        _disposed = true;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ControllerState
    {
        public uint Packet;
        public ushort Buttons;
        public byte LeftTrigger, RightTrigger;
        public short X, Y, RightX, RightY;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JoystickEvent
    {
        public uint Time;
        public short Value;
        public byte Type, Number;
    }

    [LibraryImport("xinput1_4.dll", EntryPoint = "XInputGetState")]
    private static partial uint GetState(uint player, out ControllerState state);

    [LibraryImport("libc", EntryPoint = "open", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int Open(string path, int flags);

    [LibraryImport("libc", EntryPoint = "read", SetLastError = true)]
    private static partial nint Read(SafeFileHandle fd, out JoystickEvent packet, nuint length);
}
