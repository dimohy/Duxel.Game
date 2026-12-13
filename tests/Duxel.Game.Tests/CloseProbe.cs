using System.Runtime.InteropServices;

/// <summary>Request a normal close on the probe's own window without changing desktop focus.</summary>
internal static class CloseProbe
{
    public static void Request(nint window)
    {
        if (window == 0) throw new InvalidOperationException("Window not created.");
        if (OperatingSystem.IsWindows())
        {
            if (!PostMessageW(window, 0x10, 0, 0)) throw new InvalidOperationException("WM_CLOSE was not sent.");
            return;
        }

        if (!OperatingSystem.IsLinux() || !Environment.Is64BitProcess) throw new PlatformNotSupportedException();
        nint display = XOpenDisplay(0);
        if (display == 0) throw new InvalidOperationException("Missing X11 display.");
        try
        {
            var message = new ClientMessage
            {
                Type = 33, Display = display, Window = window, Format = 32,
                MessageType = XInternAtom(display, "WM_PROTOCOLS", 1),
                Data0 = XInternAtom(display, "WM_DELETE_WINDOW", 1)
            };
            if (message.MessageType == 0 || message.Data0 == 0 || XSendEvent(display, window, 0, 0, ref message) == 0)
                throw new InvalidOperationException("WM_DELETE_WINDOW was not sent.");
        }
        finally { XCloseDisplay(display); }
    }

    // XClientMessageEvent within the LP64 XEvent union.
    [StructLayout(LayoutKind.Explicit, Size = 192)]
    private struct ClientMessage
    {
        [FieldOffset(0)] internal int Type;
        [FieldOffset(24)] internal nint Display;
        [FieldOffset(32)] internal nint Window;
        [FieldOffset(40)] internal nuint MessageType;
        [FieldOffset(48)] internal int Format;
        [FieldOffset(56)] internal nuint Data0;
    }

    [DllImport("user32.dll", ExactSpelling = true)] private static extern bool PostMessageW(nint window, uint message, nuint key, nint value);
    [DllImport("libX11.so.6")] private static extern nint XOpenDisplay(nint display);
    [DllImport("libX11.so.6")] private static extern int XCloseDisplay(nint display);
    [DllImport("libX11.so.6", CharSet = CharSet.Ansi)] private static extern nuint XInternAtom(nint display, string name, int onlyIfExists);
    [DllImport("libX11.so.6")] private static extern int XSendEvent(nint display, nint window, int propagate, nint mask, ref ClientMessage message);
}
