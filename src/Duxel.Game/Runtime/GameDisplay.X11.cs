using System.Runtime.InteropServices;

namespace Duxel.Game;

public sealed partial class GameDisplay
{
    private const string X11 = "libX11.so.6";
    private bool _wasMaximizedX, _wasMaximizedY;

    [StructLayout(LayoutKind.Sequential, Size = 192)] // space for an XEvent union on 64-bit systems
    private struct ClientMessage
    {
        public int Type;
        public nuint Serial;
        public int Sent;
        public nint Display, Window, Message;
        public int Format;
        public nint Action, First, Second, Source, Reserved;
    }

    // Linux desktop host uses X11 (including XWayland). Ask its window manager to
    // preserve normal placement, work area and monitor choice using EWMH.
    private unsafe void ApplyX11()
    {
        nint display = XOpenDisplay(0);
        if (display == 0) throw new InvalidOperationException("Cannot open the game X11 display.");
        try
        {
            nint Atom(string name) => XInternAtom(display, name, 0);
            nint wm = Atom("_NET_WM_STATE"), full = Atom("_NET_WM_STATE_FULLSCREEN");
            nint horizontal = Atom("_NET_WM_STATE_MAXIMIZED_HORZ"), vertical = Atom("_NET_WM_STATE_MAXIMIZED_VERT");
            void State(bool enable, nint first, nint second = 0)
            {
                ClientMessage message = new()
                {
                    Type = 33, Display = display, Window = _window, Message = wm, Format = 32,
                    Action = enable ? 1 : 0, First = first, Second = second, Source = 1
                };
                if (XSendEvent(display, XDefaultRootWindow(display), 0, (1 << 19) | (1 << 20), in message) == 0)
                    throw new InvalidOperationException("X11 window state request failed.");
            }
            if (AppliedMode == GameWindowMode.Windowed)
            {
                if (XGetWindowProperty(display, _window, wm, 0, 128, 0, 4, out _, out var format,
                    out var count, out _, out var data) != 0) throw new InvalidOperationException("Cannot read X11 window state.");
                try
                {
                    var states = format == 32 ? new ReadOnlySpan<nint>((void*)data, checked((int)count)) : default;
                    _wasMaximizedX = states.Contains(horizontal);
                    _wasMaximizedY = states.Contains(vertical);
                }
                finally { if (data != 0) XFree(data); }
            }
            if (AppliedMode == GameWindowMode.Fullscreen) State(false, full);
            if (Mode == GameWindowMode.Fullscreen) State(true, full);
            else if (Mode == GameWindowMode.FullWindow) State(true, horizontal, vertical);
            else
            {
                State(_wasMaximizedX, horizontal);
                State(_wasMaximizedY, vertical);
            }
            _ = XFlush(display);
        }
        finally { XCloseDisplay(display); }
    }

    [LibraryImport(X11)] private static partial nint XOpenDisplay(nint name);
    [LibraryImport(X11)] private static partial int XCloseDisplay(nint display);
    [LibraryImport(X11)] private static partial nint XDefaultRootWindow(nint display);
    [LibraryImport(X11, StringMarshalling = StringMarshalling.Utf8)] private static partial nint XInternAtom(nint display, string name, int onlyIfExists);
    [LibraryImport(X11)] private static partial int XSendEvent(nint display, nint destination, int propagate, nint mask, in ClientMessage message);
    [LibraryImport(X11)] private static partial int XGetWindowProperty(nint display, nint window, nint property, nint offset, nint length, int delete, nint type, out nint actual, out int format, out nuint count, out nuint remaining, out nint data);
    [LibraryImport(X11)] private static partial int XFree(nint pointer);
    [LibraryImport(X11)] private static partial int XFlush(nint display);
}
