using System.Numerics;
using System.Runtime.InteropServices;

namespace Duxel.Game.Content;

/// <summary>Optional Open Image Denoise 2 CPU filter. Only the host can select the native library.
/// A project supplies no paths or native entry points. All images are generated in this renderer.</summary>
internal sealed class FilmDenoiser
{
    private static readonly Lazy<FilmDenoiser> Shared = new(() => new());
    internal static FilmDenoiser Cpu => Shared.Value;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate nint CreateDevice(int kind);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void Command(nint handle);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Error(nint device, out nint message);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate nint CreateFilter(nint device, string name);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void Option(nint filter, string name, byte flag);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void Image(nint filter, string name, nint data,
        int format, nuint width, nuint height, nuint offset, nuint pixelStride, nuint rowStride);

    private readonly CreateDevice _newDevice;
    private readonly CreateFilter _newFilter;
    private readonly Command _commitDevice, _releaseDevice, _commitFilter, _executeFilter, _releaseFilter;
    private readonly Option _option;
    private readonly Image _image;
    private readonly Error _error;

    private FilmDenoiser()
    {
        var path = Environment.GetEnvironmentVariable("DUXEL_OIDN");
        if (string.IsNullOrEmpty(path) || !Path.IsPathFullyQualified(path) || !File.Exists(path))
            throw new InvalidOperationException("Set DUXEL_OIDN to the absolute path of Open Image Denoise 2, or disable denoise.");
        // Keep the native module for the lifetime of the process. OIDN loads device modules and worker libraries.
        static nint Load(string file) => NativeLibrary.Load(file, typeof(FilmDenoiser).Assembly,
            DllImportSearchPath.UseDllDirectoryForDependencies | DllImportSearchPath.System32);
        var lib = Load(path);
        // Windows OIDN asks the loader for the CPU module by basename. Resolve the
        // trusted sibling explicitly without widening the process DLL search path.
        if (OperatingSystem.IsWindows())
            Load(Path.Join(Path.GetDirectoryName(path), "OpenImageDenoise_device_cpu.dll"));
        T Bind<T>(string name) where T : Delegate =>
            Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(lib, name));
        _newDevice = Bind<CreateDevice>("oidnNewDevice");
        _commitDevice = Bind<Command>("oidnCommitDevice");
        _releaseDevice = Bind<Command>("oidnReleaseDevice");
        _error = Bind<Error>("oidnGetDeviceError");
        _newFilter = Bind<CreateFilter>("oidnNewFilter");
        _image = Bind<Image>("oidnSetSharedFilterImage");
        _option = Bind<Option>("oidnSetFilterBool");
        _commitFilter = Bind<Command>("oidnCommitFilter");
        _executeFilter = Bind<Command>("oidnExecuteFilter");
        _releaseFilter = Bind<Command>("oidnReleaseFilter");
        // Reject missing CPU plugins before tracing an expensive frame.
        _releaseDevice(Device());
    }

    private nint Device()
    {
        var device = _newDevice(1); // OIDN_DEVICE_TYPE_CPU
        if (device == 0)
        {
            Check(0);
            throw new InvalidOperationException("Open Image Denoise could not create the CPU device.");
        }
        try
        {
            _commitDevice(device);
            Check(device);
            return device;
        }
        catch
        {
            _releaseDevice(device);
            throw;
        }
    }

    private void Check(nint device)
    {
        int error = _error(device, out var message);
        if (error != 0)
            throw new InvalidOperationException($"Open Image Denoise error {error}: {Marshal.PtrToStringUTF8(message)}");
    }

    public void Apply(Vector3[] color, Vector3[] albedo, Vector3[] normals, int width, int height)
    {
        int length = checked(width * height);
        if (color.Length != length || albedo.Length != length || normals.Length != length)
            throw new ArgumentException("Denoising requires matching color, albedo and normal planes.");
        var device = Device();
        nint filter = 0;
        GCHandle c = default, a = default, n = default;
        try
        {
            filter = _newFilter(device, "RT");
            Check(device);
            if (filter == 0) throw new InvalidOperationException("Open Image Denoise did not create its RT filter.");
            c = GCHandle.Alloc(color, GCHandleType.Pinned);
            a = GCHandle.Alloc(albedo, GCHandleType.Pinned);
            n = GCHandle.Alloc(normals, GCHandleType.Pinned);
            void Set(string name, GCHandle data) =>
                _image(filter, name, data.AddrOfPinnedObject(), 3, (nuint)width, (nuint)height, 0, 0, 0);
            Set("color", c);
            Set("albedo", a);
            Set("normal", n);
            Set("output", c);
            _option(filter, "hdr", 1);
            _option(filter, "cleanAux", 1);
            _commitFilter(filter);
            Check(device);
            _executeFilter(filter);
            Check(device);
        }
        finally
        {
            if (filter != 0) _releaseFilter(filter);
            if (n.IsAllocated) n.Free();
            if (a.IsAllocated) a.Free();
            if (c.IsAllocated) c.Free();
            _releaseDevice(device);
        }
    }
}
