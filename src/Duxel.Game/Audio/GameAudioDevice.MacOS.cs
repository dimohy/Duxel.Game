using System.Runtime.InteropServices;

namespace Duxel.Game;

public sealed unsafe partial class GameAudioDevice
{
    // AudioQueue owns the buffers. Its callback only marks a buffer writable
    // and wakes the existing mixer thread. No game code runs on Core Audio.
    private sealed class MacBuffers
    {
        public readonly AutoResetEvent Wake = new(false);
        public int Returned;
    }

    [UnmanagedCallersOnly]
    private static void ReturnBuffer(nint context, nint queue, QueueBuffer* buffer)
    {
        var buffers = (MacBuffers)GCHandle.FromIntPtr(context).Target!;
        Interlocked.Or(ref buffers.Returned, (int)buffer->Mask);
        buffers.Wake.Set();
    }

    private void MacPlayback()
    {
        const int count = 4;
        var format = new StreamDescription
        {
            Rate = _mixer.SampleRate, Format = 0x6C70636D, // 'lpcm'
            Flags = 4 | 8, // signed integer, packed, native endian
            BytesPerPacket = 4, FramesPerPacket = 1, BytesPerFrame = 4, Channels = 2, Bits = 16
        };
        var state = new MacBuffers();
        using var ready = state.Wake;
        var context = GCHandle.Alloc(state);
        nint queue = 0;
        bool started = false;
        try
        {
            Check(AudioQueueNewOutput(&format, &ReturnBuffer, GCHandle.ToIntPtr(context), 0, 0, 0, out queue), "open");
            uint bytes = (uint)_block.Length * sizeof(short);
            var buffers = stackalloc QueueBuffer*[count];
            for (int i = 0; i < count; ++i)
            {
                Check(AudioQueueAllocateBuffer(queue, bytes, out buffers[i]), "allocate");
                buffers[i]->Mask = 1 << i;
            }

            int available = (1 << count) - 1;
            while (!_stopping)
            {
                for (int i = 0; i < count; ++i)
                {
                    if ((available & (1 << i)) == 0) continue;
                    QueueBuffer* buffer = buffers[i];
                    Fill(buffer->Data);
                    buffer->Length = bytes;
                    Check(AudioQueueEnqueueBuffer(queue, buffer, 0, 0), "enqueue");
                    Interlocked.Add(ref _frames, _block.Length / 2);
                }
                if (!started)
                {
                    Check(AudioQueueStart(queue, 0), "start");
                    started = true;
                }
                while (!_stopping && Volatile.Read(ref state.Returned) == 0) ready.WaitOne(25);
                available = Interlocked.Exchange(ref state.Returned, 0);
            }
        }
        finally
        {
            // Synchronous disposal ends all callbacks before releasing context.
            int stop = started ? AudioQueueStop(queue, 1) : 0;
            int close = queue == 0 ? 0 : AudioQueueDispose(queue, 1);
            context.Free();
            Check(stop != 0 ? stop : close, "close");
        }

        static void Check(int code, string operation)
        {
            if (code != 0) throw new IOException($"AudioQueue {operation} failed with status {code}.");
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StreamDescription
    {
        public double Rate;
        public uint Format, Flags, BytesPerPacket, FramesPerPacket, BytesPerFrame, Channels, Bits, Reserved;
    }

    // Only the leading fields of the system-allocated AudioQueueBuffer are used.
    [StructLayout(LayoutKind.Sequential)]
    private struct QueueBuffer
    {
        public uint Capacity;
        public short* Data;
        public uint Length;
        public nint Mask;
    }

    private const string AudioToolbox = "/System/Library/Frameworks/AudioToolbox.framework/AudioToolbox";
    [LibraryImport(AudioToolbox)]
    private static partial int AudioQueueNewOutput(StreamDescription* format,
        delegate* unmanaged<nint,nint,QueueBuffer*,void> callback, nint context, nint runLoop, nint mode, uint flags, out nint queue);
    [LibraryImport(AudioToolbox)]
    private static partial int AudioQueueAllocateBuffer(nint queue, uint bytes, out QueueBuffer* buffer);
    [LibraryImport(AudioToolbox)]
    private static partial int AudioQueueEnqueueBuffer(nint queue, QueueBuffer* buffer, uint packets, nint descriptions);
    [LibraryImport(AudioToolbox)]
    private static partial int AudioQueueStart(nint queue, nint stamp);
    [LibraryImport(AudioToolbox)]
    private static partial int AudioQueueStop(nint queue, byte immediate);
    [LibraryImport(AudioToolbox)]
    private static partial int AudioQueueDispose(nint queue, byte immediate);
}
