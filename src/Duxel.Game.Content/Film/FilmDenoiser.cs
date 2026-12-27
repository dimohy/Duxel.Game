using System.Numerics;
using System.Runtime.InteropServices;

namespace Duxel.Game.Content;

/// <summary>Removes the noise of a rendered picture with Open Image Denoise 2. The library is not part of this package. The host names
/// its file, a film project cannot.</summary>
public sealed class FilmDenoiser : IDisposable
{
    private static readonly Lazy<FilmDenoiser> Shared = new(() => new(adapter: false));
    /// <summary>One for the whole process that gives the same result on every computer.</summary>
    internal static FilmDenoiser Cpu => Shared.Value;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate nint CreateDevice(int kind);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void Command(nint handle);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Error(nint device, out nint message);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate nint CreateFilter(nint device, string name);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate nint CreateBuffer(nint device, nuint bytes);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void Copy(nint buffer, nuint offset, nuint bytes, ref Vector3 data);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void Option(nint filter, string name, byte flag);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void Image(nint filter, string name, nint buffer,
        int format, nuint width, nuint height, nuint offset, nuint pixelStride, nuint rowStride);

    private readonly CreateDevice _newDevice;
    private readonly CreateFilter _newFilter;
    private readonly CreateBuffer _newBuffer;
    private readonly Copy _write, _read;
    private readonly Command _commitDevice, _releaseDevice, _commitFilter, _executeFilter, _releaseFilter, _releaseBuffer;
    private readonly Option _option;
    private readonly Image _image;
    private readonly Error _error;
    private readonly Lock _gate = new();
    private nint _device, _color, _albedo, _normal, _colorFilter, _albedoFilter, _normalFilter;
    private int _width, _height;

    /// <summary>The kind of device that does the work, for example CUDA or CPU. An adapter without enough free memory hands over to the
    /// CPU.</summary>
    public string Device { get; private set; } = "";

    /// <param name="library">The full path of the OpenImageDenoise library. Its other files lie next to it. Without it the environment
    /// variable DUXEL_OIDN names the file.</param>
    /// <param name="adapter">Use the graphics adapter if the library can. It is much faster. The CPU gives the same result everywhere.</param>
    public FilmDenoiser(string? library = null, bool adapter = true)
    {
        string? path = library ?? Environment.GetEnvironmentVariable("DUXEL_OIDN");
        if (string.IsNullOrEmpty(path) || !Path.IsPathFullyQualified(path) || !File.Exists(path))
            throw new InvalidOperationException("Set DUXEL_OIDN to the absolute path of Open Image Denoise 2, or disable denoise.");
        // Keep the native module for the lifetime of the process. OIDN loads device modules and worker libraries.
        const DllImportSearchPath search = DllImportSearchPath.UseDllDirectoryForDependencies | DllImportSearchPath.System32;
        var lib = NativeLibrary.Load(path, typeof(FilmDenoiser).Assembly, search);
        T Bind<T>(string name) where T : Delegate =>
            Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(lib, name));
        _newDevice = Bind<CreateDevice>("oidnNewDevice");
        _commitDevice = Bind<Command>("oidnCommitDevice");
        _releaseDevice = Bind<Command>("oidnReleaseDevice");
        _error = Bind<Error>("oidnGetDeviceError");
        _newFilter = Bind<CreateFilter>("oidnNewFilter");
        _newBuffer = Bind<CreateBuffer>("oidnNewBuffer");
        _releaseBuffer = Bind<Command>("oidnReleaseBuffer");
        _write = Bind<Copy>("oidnWriteBuffer");
        _read = Bind<Copy>("oidnReadBuffer");
        _image = Bind<Image>("oidnSetFilterImage");
        _option = Bind<Option>("oidnSetFilterBool");
        _commitFilter = Bind<Command>("oidnCommitFilter");
        _executeFilter = Bind<Command>("oidnExecuteFilter");
        _releaseFilter = Bind<Command>("oidnReleaseFilter");
        if (OperatingSystem.IsWindows())
        {
            // Windows OIDN asks the loader for its modules by basename, early versions for all of them with the first device. Resolve the
            // trusted siblings explicitly without widening the process DLL search path.
            string Module(string name) => Path.Join(Path.GetDirectoryName(path), $"OpenImageDenoise_device_{name}.dll");
            NativeLibrary.Load(Module("cpu"), typeof(FilmDenoiser).Assembly, search);
            if (adapter)
                foreach (string name in (string[])["cuda", "hip", "sycl"])
                    if (File.Exists(Module(name))) NativeLibrary.TryLoad(Module(name), typeof(FilmDenoiser).Assembly, search, out _);
        }
        // The numbers are those of OIDNDeviceType.
        if (!adapter || !Open(3, "CUDA") && !Open(4, "HIP") && !Open(2, "SYCL")) OpenCpu();
    }

    private bool Open(int kind, string name)
    {
        _device = _newDevice(kind);
        if (_device != 0)
        {
            _commitDevice(_device);
            if (_error(_device, out _) == 0)
            {
                Device = name;
                return true;
            }
            _releaseDevice(_device);
            _device = 0;
        }
        // Reading the error of no device clears it.
        else _error(0, out _);
        return false;
    }

    private void OpenCpu()
    {
        if (!Open(1, "CPU")) throw new InvalidOperationException("Open Image Denoise could not create the CPU device.");
    }

    private void Check(nint device)
    {
        int error = _error(device, out var message);
        if (error != 0)
            throw new InvalidOperationException($"Open Image Denoise error {error}: {Marshal.PtrToStringUTF8(message)}");
    }

    /// <summary>Clean a picture in place.</summary>
    /// <param name="color">Linear light.</param>
    /// <param name="albedo">The plain colors of the surfaces from 0 to 1.</param>
    /// <param name="normals">The directions of the surfaces.</param>
    /// <param name="noisyGuides">Colors and directions have noise too, for example from motion blur or a lens. They are cleaned first,
    /// also in place.</param>
    public void Apply(Vector3[] color, Vector3[] albedo, Vector3[] normals, int width, int height, bool noisyGuides = false)
    {
        int length = checked(width * height);
        if (length <= 0 || color.Length != length || albedo.Length != length || normals.Length != length)
            throw new ArgumentException("Denoising requires matching color, albedo and normal planes.");
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_device == 0, this);
            try
            {
                Clean(color, albedo, normals, width, height, noisyGuides);
            }
            catch (InvalidOperationException) when (Device != "CPU")
            {
                // The adapter has too little memory or was reset. The picture is still as it came.
                Free();
                _releaseDevice(_device);
                OpenCpu();
                Clean(color, albedo, normals, width, height, noisyGuides);
            }
        }
    }

    private void Clean(Vector3[] color, Vector3[] albedo, Vector3[] normals, int width, int height, bool noisyGuides)
    {
        if (width != _width || height != _height) Prepare(width, height);
        nuint bytes = (nuint)color.Length * 12;
        _write(_color, 0, bytes, ref color[0]);
        _write(_albedo, 0, bytes, ref albedo[0]);
        _write(_normal, 0, bytes, ref normals[0]);
        if (noisyGuides)
        {
            _executeFilter(_albedoFilter);
            _executeFilter(_normalFilter);
        }
        _executeFilter(_colorFilter);
        Check(_device);
        _read(_color, 0, bytes, ref color[0]);
        if (noisyGuides)
        {
            _read(_albedo, 0, bytes, ref albedo[0]);
            _read(_normal, 0, bytes, ref normals[0]);
        }
        Check(_device);
    }

    private void Prepare(int width, int height)
    {
        Free();
        nuint bytes = (nuint)width * (nuint)height * 12;
        (_color, _albedo, _normal) = (_newBuffer(_device, bytes), _newBuffer(_device, bytes), _newBuffer(_device, bytes));
        Check(_device);
        _albedoFilter = Filter(("albedo", _albedo));
        _normalFilter = Filter(("normal", _normal));
        _colorFilter = Filter(("color", _color), ("albedo", _albedo), ("normal", _normal));
        (_width, _height) = (width, height);

        // The first picture is the one to clean.
        nint Filter(params ReadOnlySpan<(string Name, nint Buffer)> inputs)
        {
            nint filter = _newFilter(_device, "RT");
            Check(_device);
            if (filter == 0) throw new InvalidOperationException("Open Image Denoise did not create its RT filter.");
            foreach (var (name, buffer) in inputs) _image(filter, name, buffer, 3, (nuint)width, (nuint)height, 0, 0, 0);
            _image(filter, "output", inputs[0].Buffer, 3, (nuint)width, (nuint)height, 0, 0, 0);
            if (inputs.Length > 1)
            {
                _option(filter, "hdr", 1);
                _option(filter, "cleanAux", 1);
            }
            _commitFilter(filter);
            if (_error(_device, out var message) is var error and not 0)
            {
                string text = $"Open Image Denoise error {error}: {Marshal.PtrToStringUTF8(message)}";
                _releaseFilter(filter);
                throw new InvalidOperationException(text);
            }
            return filter;
        }
    }

    private void Free()
    {
        foreach (nint filter in (nint[])[_colorFilter, _albedoFilter, _normalFilter]) if (filter != 0) _releaseFilter(filter);
        foreach (nint buffer in (nint[])[_color, _albedo, _normal]) if (buffer != 0) _releaseBuffer(buffer);
        _colorFilter = _albedoFilter = _normalFilter = _color = _albedo = _normal = 0;
        _width = _height = 0;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_device == 0) return;
            Free();
            _releaseDevice(_device);
            _device = 0;
        }
    }
}
