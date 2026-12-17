using System.Runtime.InteropServices;

namespace Duxel.Game;

// Private contexts only. No swapchain and no current application window is borrowed.
// Creation, playback and disposal belong to one rendering thread.
internal abstract class FilmGlContext : IDisposable
{
    private readonly int _threadId = Environment.CurrentManagedThreadId;
    private bool _closed;

    internal static FilmGlContext Open()
    {
        FilmGlContext context = OperatingSystem.IsWindows() ? new Wgl() :
            OperatingSystem.IsLinux() ? new Egl() :
            throw new PlatformNotSupportedException("The film GPU renderer needs Windows WGL or Linux EGL.");
        try
        {
            context.Create();
            return context;
        }
        catch
        {
            context.Dispose();
            throw;
        }
    }

    protected abstract void Create();
    protected abstract nint Current { get; }
    protected nint Handle;
    protected abstract nint Resolve(string name);
    protected abstract void Close();

    internal nint Entry(string name)
    {
        var address = Resolve(name);
        return address is 0 or 1 or 2 or 3 or -1
            ? throw new PlatformNotSupportedException($"The graphics driver did not expose {name}.") : address;
    }

    internal void Check()
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        if (Environment.CurrentManagedThreadId != _threadId || Current != Handle)
            throw new InvalidOperationException("Use the offscreen GPU context on its creating thread.");
    }

    public void Dispose()
    {
        if (_closed) return;
        if (Environment.CurrentManagedThreadId != _threadId)
            throw new InvalidOperationException("Dispose the offscreen GPU context on its creating thread.");
        Close();
        _closed = true;
    }

    private sealed unsafe class Wgl : FilmGlContext
    {
        private nint _window, _dc, _module;

        [DllImport("user32", EntryPoint = "CreateWindowExW", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern nint Window(uint ex, string type, string title, uint style, int x, int y,
            int w, int h, nint parent, nint menu, nint module, nint data);
        [DllImport("user32")] private static extern nint GetDC(nint window);
        [DllImport("user32")] private static extern int ReleaseDC(nint window, nint dc);
        [DllImport("user32")] private static extern int DestroyWindow(nint window);
        [DllImport("gdi32")] private static extern int ChoosePixelFormat(nint dc, PixelFormat* format);
        [DllImport("gdi32")] private static extern int SetPixelFormat(nint dc, int id, PixelFormat* format);
        [DllImport("opengl32")] private static extern nint wglGetCurrentContext();
        [DllImport("opengl32")] private static extern nint wglCreateContext(nint dc);
        [DllImport("opengl32")] private static extern int wglDeleteContext(nint context);
        [DllImport("opengl32")] private static extern int wglMakeCurrent(nint dc, nint context);
        [DllImport("opengl32", ExactSpelling = true)] private static extern nint wglGetProcAddress(string name);

        [StructLayout(LayoutKind.Sequential)]
        private struct PixelFormat
        {
            public ushort Size, Version;
            public uint Flags;
            public byte PixelType, ColorBits, RedBits, RedShift, GreenBits, GreenShift, BlueBits, BlueShift;
            public byte AlphaBits, AlphaShift, AccumBits, AccumRed, AccumGreen, AccumBlue, AccumAlpha;
            public byte DepthBits, StencilBits, AuxBuffers, LayerType, Reserved;
            public uint LayerMask, VisibleMask, DamageMask;
        }

        protected override nint Current => wglGetCurrentContext();

        protected override void Create()
        {
            if (Current != 0) throw new InvalidOperationException("The render thread already owns an OpenGL context.");
            _module = NativeLibrary.Load(Path.Combine(Environment.SystemDirectory, "opengl32.dll"));
            // A hidden 1x1 drawable selects the installed display driver. Every draw goes to a framebuffer.
            _window = Window(0, "STATIC", "", 0x80000000, 0, 0, 1, 1, 0, 0, 0, 0);
            if (_window == 0 || (_dc = GetDC(_window)) == 0)
                throw new InvalidOperationException("Cannot open a private graphics device context.");
            PixelFormat format = new()
            {
                Size = (ushort)sizeof(PixelFormat), Version = 1,
                Flags = 0x04 | 0x20 | 0x01, // PFD_DRAW_TO_WINDOW | PFD_SUPPORT_OPENGL | PFD_DOUBLEBUFFER
                ColorBits = 32, DepthBits = 24, AlphaBits = 8
            };
            int index = ChoosePixelFormat(_dc, &format);
            if (index == 0 || SetPixelFormat(_dc, index, &format) == 0 ||
                (Handle = wglCreateContext(_dc)) == 0 || wglMakeCurrent(_dc, Handle) == 0)
                throw new PlatformNotSupportedException("Cannot initialize WGL for offline rendering.");

            // wglCreateContext only bootstraps extension lookup. Use the same core point-sprite
            // semantics as EGL for both gl_PointSize and gl_PointCoord.
            var createCore = (delegate* unmanaged[Stdcall]<nint, nint, int*, nint>)Entry("wglCreateContextAttribsARB");
            int* attrs = stackalloc int[] { 0x2091, 3, 0x2092, 3, 0x9126, 1, 0 };
            nint core = createCore(_dc, 0, attrs);
            if (core == 0)
                throw new PlatformNotSupportedException("WGL does not support an OpenGL 3.3 core context.");
            if (wglMakeCurrent(_dc, core) == 0)
            {
                wglDeleteContext(core);
                throw new InvalidOperationException("Cannot activate the WGL core context.");
            }
            wglDeleteContext(Handle);
            Handle = core;
        }

        protected override nint Resolve(string name) =>
            NativeLibrary.TryGetExport(_module, name, out var address) ? address : wglGetProcAddress(name);

        protected override void Close()
        {
            if (Handle != 0)
            {
                if (Current == Handle) wglMakeCurrent(0, 0);
                wglDeleteContext(Handle);
            }
            if (_dc != 0) ReleaseDC(_window, _dc);
            if (_window != 0) DestroyWindow(_window);
            if (_module != 0) NativeLibrary.Free(_module);
        }
    }

    private sealed unsafe class Egl : FilmGlContext
    {
        private const string Lib = "libEGL.so.1";
        [DllImport(Lib)] private static extern nint eglGetDisplay(nint display);
        [DllImport(Lib)] private static extern nint eglGetPlatformDisplay(uint platform, nint display, nint attributes);
        [DllImport(Lib)] private static extern uint eglInitialize(nint display, int* major, int* minor);
        [DllImport(Lib)] private static extern uint eglBindAPI(uint api);
        [DllImport(Lib)] private static extern nint eglGetCurrentContext();
        [DllImport(Lib)] private static extern uint eglChooseConfig(nint display, int* attributes, nint* result, int size, int* count);
        [DllImport(Lib)] private static extern nint eglCreatePbufferSurface(nint display, nint config, int* attributes);
        [DllImport(Lib)] private static extern nint eglCreateContext(nint display, nint config, nint shared, int* attributes);
        [DllImport(Lib)] private static extern uint eglMakeCurrent(nint display, nint draw, nint read, nint context);
        [DllImport(Lib)] private static extern uint eglDestroySurface(nint display, nint surface);
        [DllImport(Lib)] private static extern uint eglDestroyContext(nint display, nint context);
        [DllImport(Lib)] private static extern uint eglTerminate(nint display);
        [DllImport(Lib)] private static extern nint eglGetProcAddress(string name);

        private static readonly Lock Gate = new();
        private static nint _display;
        private static int _users;
        private bool _connected;
        private nint _buffer;
        protected override nint Current => eglGetCurrentContext();

        protected override void Create()
        {
            if (Current != 0) throw new InvalidOperationException("The render thread already owns an EGL context.");
            lock (Gate)
            {
                if (_users == 0)
                {
                    var display = eglGetDisplay(0);
                    if (display == 0 || eglInitialize(display, null, null) == 0)
                    {
                        // Headless Mesa (including CI without X11 or Wayland).
                        display = eglGetPlatformDisplay(0x31DD, 0, 0);
                        if (display == 0 || eglInitialize(display, null, null) == 0)
                            throw new PlatformNotSupportedException("Cannot initialize EGL for offline rendering.");
                    }
                    _display = display;
                }
                _users++;
                _connected = true;
            }
            const int end = 0x3038;
            int* config = stackalloc int[] { 0x3033, 1, 0x3040, 8, end }; // pbuffer, desktop GL
            int* surface = stackalloc int[] { 0x3057, 1, 0x3056, 1, end };
            int* api = stackalloc int[] { 0x3098, 3, 0x30FB, 3, 0x30FD, 1, end }; // OpenGL 3.3 core
            nint selected;
            int count;
            if (eglBindAPI(0x30A2) == 0 || eglChooseConfig(_display, config, &selected, 1, &count) == 0 || count != 1 ||
                (_buffer = eglCreatePbufferSurface(_display, selected, surface)) == 0 ||
                (Handle = eglCreateContext(_display, selected, 0, api)) == 0 ||
                eglMakeCurrent(_display, _buffer, _buffer, Handle) == 0)
                throw new PlatformNotSupportedException("An OpenGL 3.3 pbuffer is required.");
        }

        protected override nint Resolve(string name) => eglGetProcAddress(name);

        protected override void Close()
        {
            if (!_connected) return;
            if (Handle != 0)
            {
                if (Current == Handle) eglMakeCurrent(_display, 0, 0, 0);
                eglDestroyContext(_display, Handle);
            }
            if (_buffer != 0) eglDestroySurface(_display, _buffer);
            lock (Gate)
                if (--_users == 0) eglTerminate(_display);
        }
    }
}
