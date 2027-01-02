using System.Runtime.InteropServices;
using Duxel.App;

namespace Duxel.Game;

public sealed partial class GameDisplay
{
    private MacWindow? _mac;

    // The Duxel window belongs to AppKit's main queue. Render runs on a
    // different thread, which the main thread can join during shutdown.
    // Never synchronously wait for either one from the other.
    private sealed unsafe partial class MacWindow(nint window)
    {
        private const string ObjC = "/usr/lib/libobjc.A.dylib";
        private const string SystemLibrary = "/usr/lib/libSystem.B.dylib";
        private const nint Closable = 1 << 1;
        private static readonly nint MainQueue = NativeLibrary.GetExport(NativeLibrary.Load(SystemLibrary), "_dispatch_main_q");
        private readonly nint _number = Get(window, Selector("windowNumber"));
        private volatile bool _pending;
        private GameWindowMode _next;
        private volatile GameWindowMode _current;
        private Frame _original;
        private nint _style;
        private Exception? _error;

        internal GameWindowMode Apply(GameWindowMode mode)
        {
            if (_pending) return _current;
            if (_error != null) throw new InvalidOperationException("Cannot change the game window on macOS.", _error);
            var current = _current;
            if (mode == current) return current;
            _next = mode;
            _pending = true;
            var handle = GCHandle.Alloc(this);
            Dispatch(MainQueue, GCHandle.ToIntPtr(handle), &Run);
            return current;
        }

        [UnmanagedCallersOnly]
        private static void Run(nint context)
        {
            var handle = GCHandle.FromIntPtr(context);
            var target = (MacWindow)handle.Target!;
            handle.Free();
            try { target.Resize(); }
            catch (Exception e) { target._error = e; }
            finally
            {
                target._pending = false;
                DuxelApp.RequestFrame();
            }
        }

        private void Resize()
        {
            // The window may have closed while the request was queued.
            nint app = Get(Class("NSApplication"), Selector("sharedApplication"));
            if (GetArgument(app, Selector("windowWithWindowNumber:"), _number) != window) return;
            nint screen = Get(window, Selector("screen"));
            if (screen == 0) throw new InvalidOperationException("The game window is not on a display.");
            if (_current == GameWindowMode.Windowed)
            {
                _original = Bounds(window, "frame");
                _style = Get(window, Selector("styleMask"));
            }
            // Change only this window. AppKit's native full-screen animation
            // switches Spaces and cannot be reversed during the transition.
            if (_next == GameWindowMode.Fullscreen || _current == GameWindowMode.Fullscreen)
            {
                bool full = _next == GameWindowMode.Fullscreen;
                Set(window, Selector("setStyleMask:"), full ? _style & Closable : _style);
            }
            var frame = _next switch
            {
                GameWindowMode.FullWindow => Bounds(screen, "visibleFrame"),
                GameWindowMode.Fullscreen => Bounds(screen, "frame"),
                _ => _original
            };
            SetFrame(window, Selector("setFrame:display:"), frame, 1);
            _current = _next;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Frame { public double X, Y, Width, Height; }

        private static Frame Bounds(nint receiver, string property)
        {
            nint selector = Selector(property);
            if (RuntimeInformation.ProcessArchitecture != Architecture.X64) return GetFrame(receiver, selector);
            GetFrameX64(out var frame, receiver, selector);
            return frame;
        }

        [LibraryImport(SystemLibrary, EntryPoint = "dispatch_async_f")]
        private static partial void Dispatch(nint queue, nint context, delegate* unmanaged<nint, void> callback);
        [LibraryImport(ObjC, EntryPoint = "sel_registerName", StringMarshalling = StringMarshalling.Utf8)]
        private static partial nint Selector(string name);
        [LibraryImport(ObjC, EntryPoint = "objc_getClass", StringMarshalling = StringMarshalling.Utf8)]
        private static partial nint Class(string name);
        [LibraryImport(ObjC, EntryPoint = "objc_msgSend")] private static partial nint Get(nint receiver, nint selector);
        [LibraryImport(ObjC, EntryPoint = "objc_msgSend")] private static partial nint GetArgument(nint receiver, nint selector, nint argument);
        [LibraryImport(ObjC, EntryPoint = "objc_msgSend")] private static partial void Set(nint receiver, nint selector, nint value);
        [LibraryImport(ObjC, EntryPoint = "objc_msgSend")] private static partial void SetFrame(nint receiver, nint selector, Frame frame, byte display);
        [LibraryImport(ObjC, EntryPoint = "objc_msgSend")] private static partial Frame GetFrame(nint receiver, nint selector);
        [LibraryImport(ObjC, EntryPoint = "objc_msgSend_stret")] private static partial void GetFrameX64(out Frame frame, nint receiver, nint selector);
    }
}
