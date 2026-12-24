namespace Duxel.Game;

internal sealed unsafe partial class GpuDevice
{
    /// <summary>Upload is written by the CPU, Shared too but lies on the adapter when possible, Readback is read by the CPU,
    /// and Local stays on the adapter.</summary>
    internal enum Storage { Local, Upload, Shared, Readback }

    /// <summary>Storage reached by address in shaders. Data is mapped for the lifetime of all buffers except Local.</summary>
    internal sealed class Buffer(GpuDevice owner, ulong handle, ulong memory, ulong address, byte* data, long size) : IDisposable
    {
        public readonly ulong Handle = handle, Address = address;
        public readonly byte* Data = data;
        public readonly long Size = size;
        /// <summary>The ray tree that lives in the buffer.</summary>
        public (ulong Handle, ulong Address) Tree;
        /// <summary>A small buffer is a place in a larger one and returns to the free places.</summary>
        public ulong Offset { get; init; }
        public Stack<(Buffer Page, ulong Offset)>? Places;
        public Buffer? Page { get; init; }
        private ulong _memory = memory;

        public Span<T> Map<T>(int count) where T : unmanaged => (long)count * sizeof(T) <= Size
            ? new(Data, count) : throw new ArgumentOutOfRangeException(nameof(count));

        /// <summary>Only when no recorded work uses the buffer. Otherwise see Release.</summary>
        public void Dispose()
        {
            Places?.Push((Page!, Offset));
            Places = null;
            if (_memory == 0) return;
            owner._alive.Remove(this);
            if (Tree.Handle != 0) owner._vk.DestroyTree(owner._device, Tree.Handle, null);
            owner._vk.DestroyBuffer(owner._device, Handle, null);
            owner._vk.FreeMemory(owner._device, _memory, null);
            _memory = 0;
        }
    }

    private const int SmallestPlace = 8, LargestPlace = 16, PageBytes = 1 << 20;
    /// <summary>Everything that has to be destroyed before the device.</summary>
    private readonly HashSet<IDisposable> _alive = [];
    /// <summary>Free places for small buffers, by size in powers of two from 256 bytes to 64 KB.</summary>
    private readonly Stack<(Buffer Page, ulong Offset)>[] _places = [.. Enumerable.Range(SmallestPlace, LargestPlace - SmallestPlace + 1).Select(_ => new Stack<(Buffer, ulong)>())];

    /// <summary>Work that is recorded may be sent to the adapter here to make room.</summary>
    internal Buffer Allocate(long size, Storage storage, bool tree = false)
    {
        // An adapter has a few thousand allocations and each of them takes long, so small arrays share them.
        if (storage == Storage.Local && !tree && size <= 1 << LargestPlace) return Place(size);
        try
        {
            return Create(size, storage, tree);
        }
        catch (GpuMemoryException) when (_batches[^1] != null && !Failed)
        {
            // Arrays without an owner give their memory back when .NET collects them. A finalizer of the program may wait for the
            // same lock as this thread, so the wait has an end.
            Finish();
            GC.Collect();
            Task.Run(GC.WaitForPendingFinalizers).Wait(1000);
            Finish();
        }
        return Create(size, storage, tree);
    }

    private Buffer Place(long size)
    {
        int bits = Math.Max(SmallestPlace, System.Numerics.BitOperations.Log2((ulong)Math.Max(1, size - 1)) + 1);
        var places = _places[bits - SmallestPlace];
        if (places.Count == 0)
        {
            var fresh = Allocate(PageBytes, Storage.Local);
            for (int at = PageBytes - (1 << bits); at >= 0; at -= 1 << bits) places.Push((fresh, (ulong)at));
        }
        var (page, offset) = places.Pop();
        return new(this, page.Handle, 0, page.Address + offset, null, size) { Page = page, Offset = offset, Places = places };
    }

    private Buffer Create(long size, Storage storage, bool tree)
    {
        if (Failed) throw Lost(WasReset);
        // Address, storage, uniform, copy source and destination. Ray trees have a buffer and a flag of their own.
        uint usage = 0x20000 | 0x33 | (tree ? 0x100000u : Rays ? 0x80000u : 0);
        // Buffers are cleared in steps of four bytes.
        var info = new BufferInfo { Type = 12, Size = (ulong)Math.Max(16, size + 3 & ~3L), Usage = usage };
        ulong buffer = 0, memory = 0;
        Check(_vk.CreateBuffer(_device, &info, null, &buffer), "create a buffer");
        try
        {
            Requirements needs;
            _vk.GetRequirements(_device, buffer, &needs);
            uint types = needs.Types & storage switch
            {
                Storage.Local => _localTypes,
                Storage.Shared when (needs.Types & _hostTypes & _localTypes) != 0 => _hostTypes & _localTypes,
                Storage.Readback when (needs.Types & _cachedTypes) != 0 => _cachedTypes,
                _ => _hostTypes
            };
            if (types == 0) types = needs.Types;
            var flags = new Feature { Type = 1000060000, A = 2 }; // Reachable by address.
            var request = new AllocateInfo { Type = 5, Next = &flags, Size = needs.Size, MemoryType = (uint)System.Numerics.BitOperations.TrailingZeroCount(types) };
            Check(_vk.Allocate(_device, &request, null, &memory), needs.Size < 1 << 20 ? $"reserve {needs.Size + 1023 >> 10} KB" : $"reserve {needs.Size >> 20} MB");
            Check(_vk.BindBuffer(_device, buffer, memory, 0), "bind a buffer");
            byte* data = null;
            if (storage != Storage.Local) Check(_vk.Map(_device, memory, 0, ulong.MaxValue, 0, &data), "map a buffer");
            var query = new HandleInfo { Type = 1000244001, Handle = buffer };
            var result = new Buffer(this, buffer, memory, _vk.BufferAddress(_device, &query), data, size);
            _alive.Add(result);
            return result;
        }
        catch
        {
            _vk.DestroyBuffer(_device, buffer, null);
            if (memory != 0) _vk.FreeMemory(_device, memory, null);
            throw;
        }
    }

    /// <summary>One compute program with a block of captured values at binding 0 and a few push constants. It goes with the script
    /// that it belongs to.</summary>
    internal sealed class Program
    {
        private readonly GpuDevice _owner;
        private readonly Parts _parts;
        internal ulong Layout => _parts.Layout;
        internal ulong Pipeline => _parts.Pipeline;

        ~Program() => _owner.Release(_parts);

        internal Program(GpuDevice owner, ReadOnlySpan<byte> code, int constants)
        {
            _owner = owner;
            _parts = new(owner);
            owner._alive.Add(_parts);
            ref readonly var vk = ref owner._vk;
            ulong module = 0;
            try
            {
                fixed (byte* p = code)
                {
                    var info = new ModuleInfo { Type = 16, Size = (nuint)code.Length, Code = p };
                    owner.Check(vk.CreateModule(owner._device, &info, null, &module), "load a shader");
                }
                var range = new PushRange { Stages = 0x20, Size = (uint)constants };
                ulong set = owner._setLayout;
                var layout = new LayoutInfo { Type = 30, Sets = 1, SetLayouts = &set, Ranges = 1, Push = &range };
                fixed (ulong* id = &_parts.Layout) owner.Check(vk.CreateLayout(owner._device, &layout, null, id), "create a shader layout");
                fixed (byte* entry = "main\0"u8)
                fixed (ulong* id = &_parts.Pipeline)
                {
                    var width = new Feature { Type = 1000225001, A = owner._width };
                    var info = new PipelineInfo
                    {
                        Type = 29, Layout = Layout, BaseIndex = -1,
                        Stage = new() { Type = 18, Next = owner._width == 0 ? null : &width, Stage = 0x20, Module = module, Entry = entry }
                    };
                    owner.Check(vk.CreatePipelines(owner._device, 0, 1, &info, null, id), "compile a shader");
                }
            }
            finally { if (module != 0) vk.DestroyModule(owner._device, module, null); }
        }

        private sealed class Parts(GpuDevice owner) : IDisposable
        {
            public ulong Layout, Pipeline;

            public void Dispose()
            {
                if (!owner._alive.Remove(this)) return;
                if (Pipeline != 0) owner._vk.DestroyPipeline(owner._device, Pipeline, null);
                if (Layout != 0) owner._vk.DestroyLayout(owner._device, Layout, null);
            }
        }
    }
}
