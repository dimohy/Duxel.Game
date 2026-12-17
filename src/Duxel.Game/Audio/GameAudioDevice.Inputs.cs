using System.Runtime.InteropServices;

namespace Duxel.Game;

public sealed unsafe partial class GameAudioDevice
{
    [StructLayout(LayoutKind.Sequential)]
    private struct InputCaps
    {
        public ushort Manufacturer, Product;
        public uint Version;
        public fixed char Name[32];
        public uint Formats;
        public ushort Channels, Reserved;
    }

    // WinMM indices are reordered on hotplug. Match the selected interface
    // again when starting capture. Never change to a different mic silently.
    private static string? InputInterface(uint index)
    {
        const uint query = 0x800 + 12, size = 0x800 + 13;
        uint bytes = 0;
        if (InputMessage(index,size,(nuint)(&bytes),0) != 0 ||
            bytes is < 4 or > 8192 || bytes % 2 != 0) return null;
        var value = stackalloc char[(int)bytes/2];
        if (InputMessage(index,query,(nuint)value,bytes)!=0) return null;
        var name = new ReadOnlySpan<char>(value,(int)bytes/2);
        int length = name.IndexOf('\0');
        return length > 0 ? new string(name[..length]) : null;
    }

    private static GameMicrophoneList InputDevices()
    {
        List<GameMicrophone> entries = [];
        uint count = InputCount();
        for (uint i=0;i<count;i++)
        {
            InputCaps caps;
            if (InputCapabilities(i,&caps,(uint)sizeof(InputCaps))!=0 || InputInterface(i) is not { } id) continue;
            var name = new ReadOnlySpan<char>(caps.Name,32);
            int n = name.IndexOf('\0');
            entries.Add(new(id,new string(n<0 ? name : name[..n])));
        }
        return new(entries.ToArray(),count==0 ? MicrophoneState.Unavailable : null);
    }

    private static bool TryInputIndex(string id,out uint index)
    {
        index = uint.MaxValue; // WAVE_MAPPER
        if (id.Length == 0) return true;
        uint count = InputCount();
        for (uint i=0;i<count;i++)
            if (string.Equals(id,InputInterface(i),StringComparison.OrdinalIgnoreCase))
            {
                index = i;
                return true;
            }
        return false;
    }

    [LibraryImport(WinMm, EntryPoint = "waveInGetNumDevs")]
    private static partial uint InputCount();
    [LibraryImport(WinMm, EntryPoint = "waveInGetDevCapsW")]
    private static partial uint InputCapabilities(nuint index,InputCaps* caps,uint bytes);
    [LibraryImport(WinMm, EntryPoint = "waveInMessage")]
    private static partial uint InputMessage(nuint index,uint message,nuint first,nuint second);
}
