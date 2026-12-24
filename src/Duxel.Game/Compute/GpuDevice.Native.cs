using System.Runtime.InteropServices;
using System.Text;

namespace Duxel.Game;

internal sealed unsafe partial class GpuDevice
{
    // Word offsets into VkPhysicalDeviceVulkan12Features, whose flags start after the type and the next pointer.
    private const int Bytes = 6, ScalarLayout = 35, DeviceAddress = 42, Vulkan12Words = 52;
    // The same for VkPhysicalDeviceVulkan11Features and VkPhysicalDeviceFeatures2.
    private const int Shorts = 4, Vulkan11Words = 16, Doubles64 = 43, Integers64 = 44, Integers16 = 45, FeatureWords = 60;
    private const int MemoryWords = 1 + 32 * 2 + 1 + 16 * 4 + 2;

    private struct ApplicationInfo { public int Type; public void* Next; public byte* Name; public uint Version; public byte* Engine; public uint EngineVersion, ApiVersion; }
    private struct InstanceInfo { public int Type; public void* Next; public uint Flags; public ApplicationInfo* App; public uint Layers; public byte** LayerNames; public uint Extensions; public byte** ExtensionNames; }
    private struct QueueInfo { public int Type; public void* Next; public uint Flags, Family, Count; public float* Priorities; }
    private struct DeviceInfo { public int Type; public void* Next; public uint Flags, QueueCount; public QueueInfo* Queues; public uint Layers; public byte** LayerNames; public uint Extensions; public byte** ExtensionNames; public void* Features; }
    private struct Feature { public int Type; public void* Next; public uint A, B, C, D, E; }
    private struct PoolInfo { public int Type; public void* Next; public uint Flags, Family; }
    private struct BufferInfo { public int Type; public void* Next; public uint Flags; public ulong Size; public uint Usage; public int Sharing; public uint Families; public uint* Indices; }
    private struct AllocateInfo { public int Type; public void* Next; public ulong Size; public uint MemoryType; }
    private struct Requirements { public ulong Size, Alignment; public uint Types; }
    private struct HandleInfo { public int Type; public void* Next; public ulong Handle; }
    private struct ModuleInfo { public int Type; public void* Next; public uint Flags; public nuint Size; public byte* Code; }
    private struct StageInfo { public int Type; public void* Next; public uint Flags, Stage; public ulong Module; public byte* Entry; public void* Constants; }
    private struct PipelineInfo { public int Type; public void* Next; public uint Flags; public StageInfo Stage; public ulong Layout, Base; public int BaseIndex; }
    private struct PushRange { public uint Stages, Offset, Size; }
    private struct LayoutInfo { public int Type; public void* Next; public uint Flags, Sets; public ulong* SetLayouts; public uint Ranges; public PushRange* Push; }
    private struct CommandInfo { public int Type; public void* Next; public ulong Pool; public uint Level, Count; }
    private struct BeginInfo { public int Type; public void* Next; public uint Flags; public void* Inheritance; }
    private struct SubmitInfo { public int Type; public void* Next; public uint Waits; public ulong* WaitHandles; public uint* Stages; public uint Commands; public nint* Buffers; public uint Signals; public ulong* SignalHandles; }
    private struct FenceInfo { public int Type; public void* Next; public uint Flags; }
    private struct QueryInfo { public int Type; public void* Next; public uint Flags; public int Kind; public uint Count, Statistics; }
    private struct Binding { public uint Number; public int Kind; public uint Count, Stages; public ulong* Samplers; }
    private struct SetLayoutInfo { public int Type; public void* Next; public uint Flags, Count; public Binding* Bindings; }
    private struct PoolSize { public int Kind; public uint Count; }
    private struct SetPoolInfo { public int Type; public void* Next; public uint Flags, Sets, Count; public PoolSize* Sizes; }
    private struct SetInfo { public int Type; public void* Next; public ulong Pool; public uint Count; public ulong* Layouts; }
    private struct BufferRange { public ulong Buffer, Offset, Size; }
    private struct SetWrite { public int Type; public void* Next; public ulong Set; public uint Number, First, Count; public int Kind; public void* Images; public BufferRange* Buffers; public void* Views; }
    private struct Barrier { public int Type; public void* Next; public uint Source, Destination; }

    internal struct TriangleData { public int Type; public void* Next; public int Format; public ulong Vertices, Stride; public uint LastVertex; public int IndexType; public ulong Indices, Transform; }
    internal struct InstanceData { public int Type; public void* Next; public uint Pointers; public ulong Data; }
    [StructLayout(LayoutKind.Explicit)] internal struct GeometryData { [FieldOffset(0)] public TriangleData Triangles; [FieldOffset(0)] public InstanceData Instances; }
    internal struct Geometry { public int Type; public void* Next; public int Kind; public GeometryData Data; public uint Flags; }
    internal struct BuildInfo { public int Type; public void* Next; public int Kind; public uint Flags; public int Mode; public ulong Source, Destination; public uint Count; public Geometry* Geometries; public Geometry** Pointers; public ulong Scratch; }
    internal struct BuildSizes { public int Type; public void* Next; public ulong Size, UpdateScratch, BuildScratch; }
    internal struct BuildRange { public uint Primitives, Offset, FirstVertex, Transform; }
    private struct TreeInfo { public int Type; public void* Next; public uint Flags; public ulong Buffer, Offset, Size; public int Kind; public ulong Address; }

    private struct Api
    {
        private delegate* unmanaged<nint, byte*, nint> _instanceEntry;
        private delegate* unmanaged<nint, byte*, nint> _deviceEntry;
        public delegate* unmanaged<InstanceInfo*, void*, nint*, int> CreateInstance;
        public delegate* unmanaged<nint, void*, void> DestroyInstance;
        public delegate* unmanaged<nint, uint*, nint*, int> EnumerateDevices;
        public delegate* unmanaged<nint, byte*, uint*, byte*, int> EnumerateExtensions;
        public delegate* unmanaged<nint, byte*, void> GetProperties, GetFeatures;
        public delegate* unmanaged<nint, uint*, uint*, void> GetFamilies;
        public delegate* unmanaged<nint, uint*, void> GetMemory;
        public delegate* unmanaged<nint, DeviceInfo*, void*, nint*, int> CreateDevice;
        public delegate* unmanaged<nint, void*, void> DestroyDevice;
        public delegate* unmanaged<nint, int> WaitIdle;
        public delegate* unmanaged<nint, uint, uint, nint*, void> GetQueue;
        public delegate* unmanaged<nint, PoolInfo*, void*, ulong*, int> CreatePool;
        public delegate* unmanaged<nint, ulong, void*, void> DestroyPool, DestroyBuffer, FreeMemory, DestroyModule, DestroyLayout, DestroyPipeline, DestroyFence, DestroyTree, DestroyQueries, DestroySetLayout, DestroySetPool;
        public delegate* unmanaged<nint, BufferInfo*, void*, ulong*, int> CreateBuffer;
        public delegate* unmanaged<nint, ulong, Requirements*, void> GetRequirements;
        public delegate* unmanaged<nint, AllocateInfo*, void*, ulong*, int> Allocate;
        public delegate* unmanaged<nint, ulong, ulong, ulong, int> BindBuffer;
        public delegate* unmanaged<nint, ulong, ulong, ulong, uint, byte**, int> Map;
        public delegate* unmanaged<nint, HandleInfo*, ulong> BufferAddress, TreeAddress;
        public delegate* unmanaged<nint, ModuleInfo*, void*, ulong*, int> CreateModule;
        public delegate* unmanaged<nint, LayoutInfo*, void*, ulong*, int> CreateLayout;
        public delegate* unmanaged<nint, ulong, uint, PipelineInfo*, void*, ulong*, int> CreatePipelines;
        public delegate* unmanaged<nint, CommandInfo*, nint*, int> AllocateCommands;
        public delegate* unmanaged<nint, BeginInfo*, int> Begin;
        public delegate* unmanaged<nint, int> End;
        public delegate* unmanaged<nint, uint, SubmitInfo*, ulong, int> Submit;
        public delegate* unmanaged<nint, FenceInfo*, void*, ulong*, int> CreateFence;
        public delegate* unmanaged<nint, uint, ulong*, uint, ulong, int> WaitFences;
        public delegate* unmanaged<nint, uint, ulong*, int> ResetFences;
        public delegate* unmanaged<nint, int, ulong, void> BindPipeline;
        public delegate* unmanaged<nint, ulong, uint, uint, uint, void*, void> Push;
        public delegate* unmanaged<nint, uint, uint, uint, void> Dispatch;
        public delegate* unmanaged<nint, uint, uint, uint, uint, Barrier*, uint, void*, uint, void*, void> PipelineBarrier;
        public delegate* unmanaged<nint, ulong, ulong, uint, ulong*, void> CopyBuffer;
        public delegate* unmanaged<nint, ulong, ulong, ulong, uint, void> FillBuffer;
        public delegate* unmanaged<nint, QueryInfo*, void*, ulong*, int> CreateQueries;
        public delegate* unmanaged<nint, ulong, uint, uint, void> ResetQueries;
        public delegate* unmanaged<nint, uint, ulong, uint, void> WriteTime;
        public delegate* unmanaged<nint, ulong, uint, uint, nuint, void*, ulong, uint, int> GetQueries;
        public delegate* unmanaged<nint, SetLayoutInfo*, void*, ulong*, int> CreateSetLayout;
        public delegate* unmanaged<nint, SetPoolInfo*, void*, ulong*, int> CreateSetPool;
        public delegate* unmanaged<nint, SetInfo*, ulong*, int> AllocateSets;
        public delegate* unmanaged<nint, uint, SetWrite*, uint, void*, void> UpdateSets;
        public delegate* unmanaged<nint, int, ulong, uint, uint, ulong*, uint, uint*, void> BindSets;
        public delegate* unmanaged<nint, int, BuildInfo*, uint*, BuildSizes*, void> TreeSizes;
        public delegate* unmanaged<nint, TreeInfo*, void*, ulong*, int> CreateTree;
        public delegate* unmanaged<nint, uint, BuildInfo*, BuildRange**, void> BuildTrees;

        public void Load(nint library)
        {
            if (_instanceEntry == null)
            {
                _instanceEntry = (delegate* unmanaged<nint, byte*, nint>)NativeLibrary.GetExport(library, "vkGetInstanceProcAddr");
                CreateInstance = (delegate* unmanaged<InstanceInfo*, void*, nint*, int>)Find(0, "vkCreateInstance");
                return;
            }
            nint i = library;
            DestroyInstance = (delegate* unmanaged<nint, void*, void>)Find(i, "vkDestroyInstance");
            EnumerateDevices = (delegate* unmanaged<nint, uint*, nint*, int>)Find(i, "vkEnumeratePhysicalDevices");
            EnumerateExtensions = (delegate* unmanaged<nint, byte*, uint*, byte*, int>)Find(i, "vkEnumerateDeviceExtensionProperties");
            GetProperties = (delegate* unmanaged<nint, byte*, void>)Find(i, "vkGetPhysicalDeviceProperties2");
            GetFeatures = (delegate* unmanaged<nint, byte*, void>)Find(i, "vkGetPhysicalDeviceFeatures2");
            GetFamilies = (delegate* unmanaged<nint, uint*, uint*, void>)Find(i, "vkGetPhysicalDeviceQueueFamilyProperties");
            GetMemory = (delegate* unmanaged<nint, uint*, void>)Find(i, "vkGetPhysicalDeviceMemoryProperties");
            CreateDevice = (delegate* unmanaged<nint, DeviceInfo*, void*, nint*, int>)Find(i, "vkCreateDevice");
            _deviceEntry = (delegate* unmanaged<nint, byte*, nint>)Find(i, "vkGetDeviceProcAddr");
        }

        public void LoadDevice(nint d, bool rays)
        {
            DestroyDevice = (delegate* unmanaged<nint, void*, void>)Get(d, "vkDestroyDevice");
            WaitIdle = (delegate* unmanaged<nint, int>)Get(d, "vkDeviceWaitIdle");
            GetQueue = (delegate* unmanaged<nint, uint, uint, nint*, void>)Get(d, "vkGetDeviceQueue");
            CreatePool = (delegate* unmanaged<nint, PoolInfo*, void*, ulong*, int>)Get(d, "vkCreateCommandPool");
            DestroyPool = (delegate* unmanaged<nint, ulong, void*, void>)Get(d, "vkDestroyCommandPool");
            CreateBuffer = (delegate* unmanaged<nint, BufferInfo*, void*, ulong*, int>)Get(d, "vkCreateBuffer");
            DestroyBuffer = (delegate* unmanaged<nint, ulong, void*, void>)Get(d, "vkDestroyBuffer");
            GetRequirements = (delegate* unmanaged<nint, ulong, Requirements*, void>)Get(d, "vkGetBufferMemoryRequirements");
            Allocate = (delegate* unmanaged<nint, AllocateInfo*, void*, ulong*, int>)Get(d, "vkAllocateMemory");
            FreeMemory = (delegate* unmanaged<nint, ulong, void*, void>)Get(d, "vkFreeMemory");
            BindBuffer = (delegate* unmanaged<nint, ulong, ulong, ulong, int>)Get(d, "vkBindBufferMemory");
            Map = (delegate* unmanaged<nint, ulong, ulong, ulong, uint, byte**, int>)Get(d, "vkMapMemory");
            BufferAddress = (delegate* unmanaged<nint, HandleInfo*, ulong>)Get(d, "vkGetBufferDeviceAddress");
            CreateModule = (delegate* unmanaged<nint, ModuleInfo*, void*, ulong*, int>)Get(d, "vkCreateShaderModule");
            DestroyModule = (delegate* unmanaged<nint, ulong, void*, void>)Get(d, "vkDestroyShaderModule");
            CreateLayout = (delegate* unmanaged<nint, LayoutInfo*, void*, ulong*, int>)Get(d, "vkCreatePipelineLayout");
            DestroyLayout = (delegate* unmanaged<nint, ulong, void*, void>)Get(d, "vkDestroyPipelineLayout");
            CreatePipelines = (delegate* unmanaged<nint, ulong, uint, PipelineInfo*, void*, ulong*, int>)Get(d, "vkCreateComputePipelines");
            DestroyPipeline = (delegate* unmanaged<nint, ulong, void*, void>)Get(d, "vkDestroyPipeline");
            AllocateCommands = (delegate* unmanaged<nint, CommandInfo*, nint*, int>)Get(d, "vkAllocateCommandBuffers");
            Begin = (delegate* unmanaged<nint, BeginInfo*, int>)Get(d, "vkBeginCommandBuffer");
            End = (delegate* unmanaged<nint, int>)Get(d, "vkEndCommandBuffer");
            Submit = (delegate* unmanaged<nint, uint, SubmitInfo*, ulong, int>)Get(d, "vkQueueSubmit");
            CreateFence = (delegate* unmanaged<nint, FenceInfo*, void*, ulong*, int>)Get(d, "vkCreateFence");
            DestroyFence = (delegate* unmanaged<nint, ulong, void*, void>)Get(d, "vkDestroyFence");
            WaitFences = (delegate* unmanaged<nint, uint, ulong*, uint, ulong, int>)Get(d, "vkWaitForFences");
            ResetFences = (delegate* unmanaged<nint, uint, ulong*, int>)Get(d, "vkResetFences");
            BindPipeline = (delegate* unmanaged<nint, int, ulong, void>)Get(d, "vkCmdBindPipeline");
            Push = (delegate* unmanaged<nint, ulong, uint, uint, uint, void*, void>)Get(d, "vkCmdPushConstants");
            Dispatch = (delegate* unmanaged<nint, uint, uint, uint, void>)Get(d, "vkCmdDispatch");
            PipelineBarrier = (delegate* unmanaged<nint, uint, uint, uint, uint, Barrier*, uint, void*, uint, void*, void>)Get(d, "vkCmdPipelineBarrier");
            CopyBuffer = (delegate* unmanaged<nint, ulong, ulong, uint, ulong*, void>)Get(d, "vkCmdCopyBuffer");
            FillBuffer = (delegate* unmanaged<nint, ulong, ulong, ulong, uint, void>)Get(d, "vkCmdFillBuffer");
            CreateQueries = (delegate* unmanaged<nint, QueryInfo*, void*, ulong*, int>)Get(d, "vkCreateQueryPool");
            DestroyQueries = (delegate* unmanaged<nint, ulong, void*, void>)Get(d, "vkDestroyQueryPool");
            ResetQueries = (delegate* unmanaged<nint, ulong, uint, uint, void>)Get(d, "vkCmdResetQueryPool");
            WriteTime = (delegate* unmanaged<nint, uint, ulong, uint, void>)Get(d, "vkCmdWriteTimestamp");
            GetQueries = (delegate* unmanaged<nint, ulong, uint, uint, nuint, void*, ulong, uint, int>)Get(d, "vkGetQueryPoolResults");
            CreateSetLayout = (delegate* unmanaged<nint, SetLayoutInfo*, void*, ulong*, int>)Get(d, "vkCreateDescriptorSetLayout");
            DestroySetLayout = (delegate* unmanaged<nint, ulong, void*, void>)Get(d, "vkDestroyDescriptorSetLayout");
            CreateSetPool = (delegate* unmanaged<nint, SetPoolInfo*, void*, ulong*, int>)Get(d, "vkCreateDescriptorPool");
            DestroySetPool = (delegate* unmanaged<nint, ulong, void*, void>)Get(d, "vkDestroyDescriptorPool");
            AllocateSets = (delegate* unmanaged<nint, SetInfo*, ulong*, int>)Get(d, "vkAllocateDescriptorSets");
            UpdateSets = (delegate* unmanaged<nint, uint, SetWrite*, uint, void*, void>)Get(d, "vkUpdateDescriptorSets");
            BindSets = (delegate* unmanaged<nint, int, ulong, uint, uint, ulong*, uint, uint*, void>)Get(d, "vkCmdBindDescriptorSets");
            if (!rays) return;
            TreeSizes = (delegate* unmanaged<nint, int, BuildInfo*, uint*, BuildSizes*, void>)Get(d, "vkGetAccelerationStructureBuildSizesKHR");
            CreateTree = (delegate* unmanaged<nint, TreeInfo*, void*, ulong*, int>)Get(d, "vkCreateAccelerationStructureKHR");
            DestroyTree = (delegate* unmanaged<nint, ulong, void*, void>)Get(d, "vkDestroyAccelerationStructureKHR");
            TreeAddress = (delegate* unmanaged<nint, HandleInfo*, ulong>)Get(d, "vkGetAccelerationStructureDeviceAddressKHR");
            BuildTrees = (delegate* unmanaged<nint, uint, BuildInfo*, BuildRange**, void>)Get(d, "vkCmdBuildAccelerationStructuresKHR");
        }

        private readonly nint Find(nint instance, string name) => Entry(_instanceEntry, instance, name);
        private readonly nint Get(nint device, string name) => Entry(_deviceEntry, device, name);

        private static nint Entry(delegate* unmanaged<nint, byte*, nint> source, nint owner, string name)
        {
            fixed (byte* text = Encoding.ASCII.GetBytes(name + '\0'))
            {
                nint entry = source(owner, text);
                return entry != 0 ? entry : throw new PlatformNotSupportedException($"The Vulkan driver has no {name}.");
            }
        }
    }
}
