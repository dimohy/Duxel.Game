using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Duxel.Game;

public sealed partial class GameDisplay
{
    private WindowPlacement _windowed;
    private int _style;

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct WindowPlacement
    {
        public int Size, Flags, Show, MinX, MinY, MaxX, MaxY;
        public Rect Normal;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { public int Size; public Rect Screen, Work; public int Flags; }

    private void ApplyWindows()
    {
        const int styleIndex = -16, popup = unchecked((int)0x80000000), overlapped = 0x00cf0000;
        const uint keepZ = 4 | 16 | 32; // NOZORDER | NOACTIVATE | FRAMECHANGED
        static void Check(int result)
        {
            if (result == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
        void Style(int style)
        {
            if (SetWindowLongW(_window, styleIndex, style) == 0 && Marshal.GetLastPInvokeError() != 0)
                throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
        if (Mode == GameWindowMode.Windowed)
        {
            Style(_style);
            Check(SetWindowPlacement(_window, in _windowed));
            Check(SetWindowPos(_window, 0, 0, 0, 0, 0, keepZ | 1 | 2));
            return;
        }
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        Check(GetMonitorInfoW(MonitorFromWindow(_window, 2), ref info));
        if (AppliedMode == GameWindowMode.Windowed)
        {
            _windowed = new() { Size = Marshal.SizeOf<WindowPlacement>() };
            Check(GetWindowPlacement(_window, ref _windowed));
            _style = GetWindowLongW(_window, styleIndex);
            Check(_style);
            // Remember the maximized state but never include it in the borderless style.
            if (_windowed.Show == 3) _ = ShowWindow(_window, 9);
            Style((_style & ~(overlapped | 0x01000000)) | popup);
        }
        var box = Mode == GameWindowMode.Fullscreen ? info.Screen : info.Work;
        Check(SetWindowPos(_window, 0, box.Left, box.Top, box.Right - box.Left, box.Bottom - box.Top, keepZ));
    }

    [LibraryImport("user32", SetLastError = true)] private static partial int GetWindowPlacement(nint window, ref WindowPlacement placement);
    [LibraryImport("user32", SetLastError = true)] private static partial int SetWindowPlacement(nint window, in WindowPlacement placement);
    [LibraryImport("user32", SetLastError = true)] private static partial int GetWindowLongW(nint window, int index);
    [LibraryImport("user32", SetLastError = true)] private static partial int SetWindowLongW(nint window, int index, int value);
    [LibraryImport("user32", SetLastError = true)] private static partial int SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [LibraryImport("user32")] private static partial nint MonitorFromWindow(nint window, uint flags);
    [LibraryImport("user32", SetLastError = true)] private static partial int GetMonitorInfoW(nint monitor, ref MonitorInfo info);
    [LibraryImport("user32")] private static partial int ShowWindow(nint window, int command);
}
