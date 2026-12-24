using System.Runtime.InteropServices;

namespace Duxel.Game;

/// <summary>A private Vulkan device for calculations. It has no window and shares nothing with the interface renderer.
/// The owner makes sure that only one thread uses it at a time.</summary>
internal sealed unsafe partial class GpuDevice : IDisposable
{
    private readonly nint _library, _instance, _device, _queue;
    private readonly ulong _pool;
    private readonly uint _hostTypes, _cachedTypes, _localTypes, _uniformAlignment;
    private readonly float _tick;
    /// <summary>The digits of a time that count.</summary>
    private readonly ulong _clock;
    internal readonly bool IsIntel;
    /// <summary>The number of elements that a program calculates together, or zero to leave it to the driver.</summary>
    private readonly uint _width;
    private readonly Api _vk;

    public string Name { get; }
    public bool Integrated { get; }
    /// <summary>The adapter calculates with double. Otherwise shaders use float instead.</summary>
    public bool Doubles { get; }
    /// <summary>The adapter finds ray hits in hardware.</summary>
    public bool Rays { get; }
    internal uint ScratchAlignment { get; }

    /// <summary>Open the fastest adapter. The reason describes why there is none.</summary>
    public static GpuDevice? TryOpen(out string reason)
    {
        try
        {
            reason = "";
            return new GpuDevice();
        }
        catch (Exception error) when (error is PlatformNotSupportedException or DllNotFoundException
            or EntryPointNotFoundException or InvalidOperationException)
        {
            reason = error.Message;
            return null;
        }
    }

    private GpuDevice()
    {
        if (!NativeLibrary.TryLoad(OperatingSystem.IsWindows() ? "vulkan-1.dll" : "libvulkan.so.1", out _library))
            throw new PlatformNotSupportedException("The Vulkan loader is not installed.");
        try
        {
            _vk.Load(_library);
            uint version = 1u << 22 | 2 << 12; // Vulkan 1.2
            var app = new ApplicationInfo { ApiVersion = version };
            var instance = new InstanceInfo { Type = 1, App = &app };
            nint handle;
            Check(_vk.CreateInstance(&instance, null, &handle), "create an instance");
            _instance = handle;
            _vk.Load(_instance);

            uint count = 0;
            Check(_vk.EnumerateDevices(_instance, &count, null), "list adapters");
            var adapters = new nint[count];
            fixed (nint* p = adapters) Check(_vk.EnumerateDevices(_instance, &count, p), "list adapters");
            nint adapter = 0;
            int best = 0;
            var properties = stackalloc byte[PropertiesSize];
            foreach (nint candidate in adapters.AsSpan(0, (int)count))
            {
                // A graphics card first, then the graphics part of the processor, then a virtual machine. An adapter that is itself
                // a program on the CPU is only for tests.
                int score = Describe(candidate, properties, out _, out uint api) switch { 2 => 4, 1 => 3, 3 => 2, 4 when Gpu.Mode == GpuMode.Adapter => 1, _ => 0 };
                if (score <= best || api < version || !Supports(candidate, out _, out _)) continue;
                (adapter, best) = (candidate, score);
            }
            if (adapter == 0) throw new PlatformNotSupportedException("No graphics adapter can run calculations.");
            Integrated = Describe(adapter, properties, out string name, out _) == 1;
            Name = name;
            IsIntel = *(uint*)(properties + 24) == 0x8086;
            _tick = *(float*)(properties + 736);
            _uniformAlignment = (uint)Math.Max(16, *(ulong*)(properties + 632));
            ScratchAlignment = *(uint*)(properties + PropertiesSize - 64 + 56);
            Supports(adapter, out bool doubles, out bool traced);
            (Doubles, Rays) = (doubles, traced);
            // Intel's compiler often takes 32 where 16 are faster.
            if (IsIntel && CanHaveWidth(adapter, 16)) _width = 16;

            uint family = ComputeFamily(adapter, out int digits);
            _clock = ulong.MaxValue >> 64 - digits;
            float priority = 1;
            var queue = new QueueInfo { Type = 2, Family = family, Count = 1, Priorities = &priority };
            var rays = new Feature { Type = 1000348013, A = 1 };
            var trees = new Feature { Type = 1000150013, Next = &rays, A = 1 };
            var newer = stackalloc uint[Vulkan12Words];
            var old = stackalloc uint[Vulkan11Words];
            var core = stackalloc uint[FeatureWords];
            var widths = new Feature { Type = 1000225002, Next = Rays ? &trees : null, A = 1 };
            Chain(core, old, newer, _width != 0 ? &widths : widths.Next);
            newer[Bytes] = newer[ScalarLayout] = newer[DeviceAddress] = old[Shorts] = core[Integers64] = core[Integers16] = 1;
            core[Doubles64] = Doubles ? 1u : 0;
            fixed (byte* a = RayExtensions[0], b = RayExtensions[1], c = RayExtensions[2], width = WidthExtension)
            {
                var names = stackalloc byte*[4] { a, b, c, width };
                uint first = Rays ? 0u : 3, end = _width == 0 ? 3u : 4;
                var device = new DeviceInfo { Type = 3, Next = core, QueueCount = 1, Queues = &queue, Extensions = end - first, ExtensionNames = names + first };
                Check(_vk.CreateDevice(adapter, &device, null, &handle), "open the adapter");
            }
            _device = handle;
            _vk.LoadDevice(_device, Rays);
            _vk.GetQueue(_device, family, 0, &handle);
            _queue = handle;
            var pool = new PoolInfo { Type = 39, Flags = 2, Family = family };
            ulong id;
            Check(_vk.CreatePool(_device, &pool, null, &id), "create a command pool");
            _pool = id;

            var memory = stackalloc uint[MemoryWords];
            _vk.GetMemory(adapter, memory);
            for (int i = 0; i < memory[0]; i++)
            {
                uint flags = memory[1 + 2 * i];
                if ((flags & 1) != 0) _localTypes |= 1u << i;
                if ((flags & 6) != 6) continue;
                _hostTypes |= 1u << i;
                if ((flags & 8) != 0) _cachedTypes |= 1u << i;
            }
            Prepare();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private static readonly byte[][] RayExtensions =
    [
        "VK_KHR_acceleration_structure\0"u8.ToArray(), "VK_KHR_ray_query\0"u8.ToArray(),
        "VK_KHR_deferred_host_operations\0"u8.ToArray()
    ];
    private static readonly byte[] WidthExtension = "VK_EXT_subgroup_size_control\0"u8.ToArray();

    // VkPhysicalDeviceProperties2, then VkPhysicalDeviceAccelerationStructurePropertiesKHR in the last 64 bytes.
    private const int PropertiesSize = 840 + 64;

    private uint Describe(nint adapter, byte* data, out string name, out uint api, void* more = null)
    {
        new Span<byte>(data, PropertiesSize).Clear();
        *(int*)data = 1000059001;
        byte* tree = data + PropertiesSize - 64;
        *(int*)tree = 1000150014;
        *(void**)(tree + 8) = more;
        *(void**)(data + 8) = tree;
        _vk.GetProperties(adapter, data);
        api = *(uint*)(data + 16);
        name = Marshal.PtrToStringUTF8((nint)(data + 36))!;
        return *(uint*)(data + 32);
    }

    private static void Chain(uint* core, uint* old, uint* newer, void* last)
    {
        new Span<uint>(core, FeatureWords).Clear();
        new Span<uint>(old, Vulkan11Words).Clear();
        new Span<uint>(newer, Vulkan12Words).Clear();
        (core[0], old[0], newer[0]) = (1000059000, 49, 51);
        *(void**)(core + 2) = old;
        *(void**)(old + 2) = newer;
        *(void**)(newer + 2) = last;
    }

    private bool Supports(nint adapter, out bool doubles, out bool traced)
    {
        traced = HasExtensions(adapter, RayExtensions);
        var rays = new Feature { Type = 1000348013 };
        var trees = new Feature { Type = 1000150013, Next = &rays };
        var newer = stackalloc uint[Vulkan12Words];
        var old = stackalloc uint[Vulkan11Words];
        var core = stackalloc uint[FeatureWords];
        Chain(core, old, newer, traced ? &trees : null);
        _vk.GetFeatures(adapter, (byte*)core);
        traced &= rays.A != 0 && trees.A != 0;
        doubles = core[Doubles64] != 0;
        return core[Integers64] != 0 && core[Integers16] != 0 && old[Shorts] != 0 && newer[Bytes] != 0 && newer[ScalarLayout] != 0 &&
            newer[DeviceAddress] != 0 && ComputeFamily(adapter, out _) != uint.MaxValue;
    }

    private bool CanHaveWidth(nint adapter, uint width)
    {
        if (!HasExtensions(adapter, [WidthExtension])) return false;
        var widths = new Feature { Type = 1000225002 };
        var newer = stackalloc uint[Vulkan12Words];
        var old = stackalloc uint[Vulkan11Words];
        var core = stackalloc uint[FeatureWords];
        Chain(core, old, newer, &widths);
        _vk.GetFeatures(adapter, (byte*)core);
        // The smallest and largest width, how many of them a group of 64 elements may have, and where a program can choose.
        var limits = new Feature { Type = 1000225000 };
        var properties = stackalloc byte[PropertiesSize];
        Describe(adapter, properties, out _, out _, &limits);
        return widths.A != 0 && limits.A <= width && width <= limits.B && limits.C * width >= 64 && (limits.D & 0x20) != 0;
    }

    private bool HasExtensions(nint adapter, byte[][] wanted)
    {
        uint count = 0;
        if (_vk.EnumerateExtensions(adapter, null, &count, null) != 0) return false;
        var list = new byte[count * 260];
        fixed (byte* p = list)
        {
            if (_vk.EnumerateExtensions(adapter, null, &count, p) != 0) return false;
            foreach (var name in wanted)
            {
                bool found = false;
                for (int i = 0; i < count && !found; i++)
                    found = MemoryMarshal.CreateReadOnlySpanFromNullTerminated(p + i * 260).SequenceEqual(name.AsSpan(0, name.Length - 1));
                if (!found) return false;
            }
        }
        return true;
    }

    // Intel's compute-only family finds wrong ray hits when two submissions overlap, even with barriers between them. The family that
    // also draws finds the right ones.
    private uint ComputeFamily(nint adapter, out int digits)
    {
        uint count = 0;
        digits = 64;
        _vk.GetFamilies(adapter, &count, null);
        var families = new uint[count * 6];
        uint fallback = uint.MaxValue;
        fixed (uint* p = families) _vk.GetFamilies(adapter, &count, p);
        for (uint i = 0; i < count; i++)
        {
            // Time measurements are needed to divide long work.
            uint flags = families[i * 6];
            int time = (int)families[i * 6 + 2];
            if (time == 0 || (flags & 3) != 3 && ((flags & 2) == 0 || fallback != uint.MaxValue)) continue;
            digits = time;
            if ((flags & 3) == 3) return i;
            fallback = i;
        }
        return fallback;
    }

    private const string WasReset = "The graphics adapter stopped responding and was reset.";
    /// <summary>For tests: change the result of a call.</summary>
    internal static Func<int, string, int>? Fault { get; set; }

    internal void Check(int result, string action) => Judge(Fault == null ? result : Fault(result, action), action);

    private void Judge(int result, string action)
    {
        if (result >= 0) return;
        if (result is -1 or -2 or -5 or -10) throw new GpuMemoryException($"The graphics adapter has too little free memory to {action}.");
        if (result != -4) throw new InvalidOperationException($"The graphics driver could not {action} (Vulkan {result}).");
        Lose();
        throw new InvalidOperationException(WasReset);
    }

    /// <summary>Free everything, also after a reset. Buffers and programs that are released later need nothing more.</summary>
    public void Dispose()
    {
        Failed = true;
        if (_device != 0)
        {
            _vk.WaitIdle(_device);
            Retire();
            if (_pool != 0) _vk.DestroyPool(_device, _pool, null);
            _vk.DestroyDevice(_device, null);
        }
        if (_instance != 0) _vk.DestroyInstance(_instance, null);
        if (_library != 0) NativeLibrary.Free(_library);
    }
}

/// <summary>An array or a program finds no more room. The CPU can still run the loop.</summary>
internal sealed class GpuMemoryException(string message) : InvalidOperationException(message);
