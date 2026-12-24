using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Duxel.Game;

internal sealed unsafe partial class GpuDevice
{
    /// <summary>Barriers wait for the building of trees too. Set with the first tree.</summary>
    private bool _hasTrees;

    /// <summary>The triangles of a MeshRayScene on the adapter, and the tree that rays search. Vulkan wants two levels: the upper one
    /// holds the lower one once and unmoved.</summary>
    internal sealed class Scene(GpuDevice device)
    {
        private static readonly ConditionalWeakTable<MeshRayScene, Scene> Known = [];
        private readonly GpuDevice _device = device;
        private Buffer? _triangles, _lower, _upper, _place, _scratch;
        private ulong _upperScratch;
        private int _room, _version;

        ~Scene() => Release();

        public static Scene Of(GpuDevice device, MeshRayScene source)
        {
            if (Known.TryGetValue(source, out var known) && known._device == device) return known;
            Known.AddOrUpdate(source, known = new(device));
            return known;
        }

        public Buffer Triangles => _triangles!;
        public Buffer Tree => _upper!;

        /// <summary>Make room for a number of triangles, so that the addresses are known before the trees are built.</summary>
        public void Reserve(int count)
        {
            if (count <= _room) return;
            Release();
            // A little more, so that a scene that grows step by step keeps its place for a while.
            int room = checked(count + count / 4);
            try
            {
                _triangles = _device.Allocate((long)room * sizeof(MeshRayScene.Triangle), Storage.Local);
                _place = _device.Allocate(64, Storage.Local);
                var (corners, instance) = (Corners(room), Instance());
                var (lower, upper) = (Lower(&corners), Upper(&instance));
                BuildSizes low = _device.SizeOf(&lower, (uint)room), high = _device.SizeOf(&upper, 1);
                _lower = _device.AllocateTree(low.Size, 1);
                _upper = _device.AllocateTree(high.Size, 0);
                ulong align = Math.Max(1, _device.ScratchAlignment);
                _upperScratch = (low.BuildScratch + align - 1) / align * align;
                _scratch = _device.Allocate((long)(_upperScratch + high.BuildScratch + align), Storage.Local);
            }
            catch
            {
                Release();
                throw;
            }
            // The identity matrix, visible to all rays, and which tree stands there.
            var words = stackalloc uint[16];
            new Span<uint>(words, 16).Clear();
            words[0] = words[5] = words[10] = BitConverter.SingleToUInt32Bits(1);
            words[12] = 0xFF000000;
            *(ulong*)(words + 14) = _lower.Tree.Address;
            _device.Upload(_place, new(words, 64));
            _room = room;
        }

        /// <summary>Send the triangles and build the trees when the scene changed.</summary>
        public void Prepare(MeshRayScene source)
        {
            if (_version == source.Version) return;
            _device._hasTrees = true;
            var triangles = source.Finished;
            _device.Upload(_triangles!, MemoryMarshal.AsBytes(triangles));
            var (corners, instance) = (Corners(triangles.Length), Instance());
            var (lower, upper) = (Lower(&corners), Upper(&instance));
            _device.Order([_triangles!], [_lower!, _scratch!]);
            _device.Build(&lower, (uint)triangles.Length);
            _device.Order([_lower!, _place!], [_upper!, _scratch!]);
            _device.Build(&upper, 1);
            // The adapter works on it while the CPU goes on.
            _device.Submit();
            _version = source.Version;
        }

        private Geometry Corners(int count) => new()
        {
            Type = 1000150006, Kind = 0,
            Data = new() { Triangles = new() { Type = 1000150005, Format = 106, Vertices = _triangles!.Address, Stride = 16, LastVertex = (uint)count * 3 - 1, IndexType = 1000165000 } }
        };

        private Geometry Instance() => new() { Type = 1000150006, Kind = 2, Data = new() { Instances = new() { Type = 1000150004, Data = _place!.Address } } };

        private BuildInfo Lower(Geometry* corners) => Describe(corners, 1, _lower, 0);
        private BuildInfo Upper(Geometry* instance) => Describe(instance, 0, _upper, _upperScratch);

        private BuildInfo Describe(Geometry* geometry, int kind, Buffer? target, ulong scratch) => new()
        {
            Type = 1000150000, Kind = kind, Flags = 4, Count = 1, Geometries = geometry, Destination = target?.Tree.Handle ?? 0,
            Scratch = _scratch == null ? 0 : Aligned(_scratch.Address) + scratch
        };

        private ulong Aligned(ulong address)
        {
            ulong align = Math.Max(1, _device.ScratchAlignment);
            return (address + align - 1) / align * align;
        }

        private void Release()
        {
            foreach (var buffer in (ReadOnlySpan<Buffer?>)[_upper, _lower, _scratch, _place, _triangles]) _device.Release(buffer);
            _upper = _lower = _scratch = _place = _triangles = null;
            (_room, _version) = (0, 0);
        }
    }

    private BuildSizes SizeOf(BuildInfo* info, uint count)
    {
        var sizes = new BuildSizes { Type = 1000150020 };
        _vk.TreeSizes(_device, 1, info, &count, &sizes);
        return sizes;
    }

    private void Build(BuildInfo* info, uint count)
    {
        var range = new BuildRange { Primitives = count };
        var ranges = &range;
        _vk.BuildTrees(Open().List, 1, info, &ranges);
    }

    /// <summary>A buffer with an empty tree in it.</summary>
    private Buffer AllocateTree(ulong size, int kind)
    {
        var buffer = Allocate((long)size, Storage.Local, true);
        try
        {
            var info = new TreeInfo { Type = 1000150017, Buffer = buffer.Handle, Size = size, Kind = kind };
            ulong tree;
            Check(_vk.CreateTree(_device, &info, null, &tree), "create a ray tree");
            var query = new HandleInfo { Type = 1000150002, Handle = tree };
            buffer.Tree = (tree, _vk.TreeAddress(_device, &query));
            return buffer;
        }
        catch
        {
            buffer.Dispose();
            throw;
        }
    }
}
