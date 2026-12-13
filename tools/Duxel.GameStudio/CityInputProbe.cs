using System.Runtime.InteropServices;
using System.Diagnostics;

/// <summary>Send one E key tap to this benchmark's own window. No desktop-wide input or focus changes.</summary>
internal sealed class CityInputProbe : IDisposable
{
    private readonly nint _window;
    private readonly nint _display;
    private KeyEvent _key;

    public CityInputProbe(nint window)
    {
        if (window == 0) throw new InvalidOperationException("Missing benchmark window.");
        _window = window;
        if (OperatingSystem.IsWindows()) return;
        if (!OperatingSystem.IsLinux() || !Environment.Is64BitProcess) throw new PlatformNotSupportedException();
        _display = XOpenDisplay(0);
        if (_display == 0) throw new InvalidOperationException("Cannot open the benchmark X11 connection.");
        _key = new() { Display = _display, Window = window, Root = XDefaultRootWindow(_display),
            SameScreen = 1, Sent = 1, Detail = XKeysymToKeycode(_display, 'e') };
        if (_key.Detail == 0)
        {
            XCloseDisplay(_display);
            throw new InvalidOperationException("The current keymap has no E key.");
        }
    }

    public long Tap()
    {
        long timestamp = Stopwatch.GetTimestamp();
        if (OperatingSystem.IsWindows())
        {
            if (!PostMessageW(_window, 0x100, 'E', 0x120001) ||
                !PostMessageW(_window, 0x101, 'E', unchecked((nint)0xc0120001)))
                throw new InvalidOperationException("Cannot post a tap to the benchmark window.");
        }
        else
        {
            _key.Type = 2;
            int press = XSendEvent(_display, _window, 0, 1, ref _key);
            _key.Type = 3;
            int release = XSendEvent(_display, _window, 0, 2, ref _key);
            if (press == 0 || release == 0) throw new InvalidOperationException("X11 did not accept the benchmark tap.");
            XFlush(_display);
        }
        return timestamp;
    }

    public void Dispose()
    {
        if (_display != 0) XCloseDisplay(_display);
    }

    // XKeyEvent within XEvent, LP64. Only the normal E key is used to cycle construction tools.
    [StructLayout(LayoutKind.Explicit, Size = 192)]
    private struct KeyEvent
    {
        [FieldOffset(0)] internal int Type;
        [FieldOffset(16)] internal int Sent;
        [FieldOffset(24)] internal nint Display;
        [FieldOffset(32)] internal nint Window;
        [FieldOffset(40)] internal nint Root;
        [FieldOffset(84)] internal uint Detail;
        [FieldOffset(88)] internal int SameScreen;
    }

    [DllImport("user32.dll", ExactSpelling = true)] private static extern bool PostMessageW(nint window, uint message, nuint key, nint value);
    [DllImport("libX11.so.6")] private static extern nint XOpenDisplay(nint display);
    [DllImport("libX11.so.6")] private static extern int XCloseDisplay(nint display);
    [DllImport("libX11.so.6")] private static extern nint XDefaultRootWindow(nint display);
    [DllImport("libX11.so.6")] private static extern byte XKeysymToKeycode(nint display, nuint key);
    [DllImport("libX11.so.6")] private static extern int XSendEvent(nint display, nint window, int propagate, nint mask, ref KeyEvent value);
    [DllImport("libX11.so.6")] private static extern int XFlush(nint display);
}
