using System.Runtime.InteropServices;

namespace Duxel.Game;

/// <summary>Owns a stereo output worker. The mixer can also be used offline without a device.</summary>
public sealed unsafe partial class GameAudioDevice : IDisposable
{
    private readonly AudioMixer _mixer;
    private readonly Thread _thread;
    private readonly float[] _block;
    private volatile bool _stopping;
    private volatile Exception? _fault;
    private long _frames;
    public long SubmittedFrames => Interlocked.Read(ref _frames);
    public Exception? Fault => _fault;
    public bool Running => !_stopping && _fault == null && SubmittedFrames > 0;

    public GameAudioDevice(AudioMixer mixer) : this(mixer, null) { }

    private GameAudioDevice(AudioMixer mixer, VoiceOutput? voice)
    {
        _voice = voice;
        _mixer = mixer ?? throw new ArgumentNullException(nameof(mixer));
        _block = new float[mixer.SampleRate / 100 * 2];
        _thread = new Thread(Run) { IsBackground = true, Name = "Duxel audio" };
        _thread.Start();
    }

    private void Run()
    {
        try
        {
            if (OperatingSystem.IsWindows()) WindowsPlayback();
            else if (OperatingSystem.IsLinux()) LinuxPlayback();
            else if (OperatingSystem.IsMacOS()) MacPlayback();
            else throw new PlatformNotSupportedException("No audio backend is available.");
        }
        catch (Exception e) { _fault = e; }
    }

    private void Fill(short* buffer)
    {
        if (_voice != null) _voice.Fill(_block);
        else _mixer.Mix(_block);
        for (int i = 0; i < _block.Length; ++i) buffer[i] = (short)MathF.Round(_block[i] * short.MaxValue);
    }

    public void Dispose()
    {
        _stopping = true;
        if (!_thread.Join(TimeSpan.FromSeconds(3)))
            throw new TimeoutException("The audio output did not shut down within three seconds.");
    }

    // The device owns each prepared block until WHDR_DONE. No managed buffer is moved while in use.
    private void WindowsPlayback()
    {
        const int count = 4;
        const uint eventCallback = 0x50000, done = 1;
        using var ready = new AutoResetEvent(false);
        var format = new WaveFormat
        {
            Tag = 1, Channels = 2, Rate = (uint)_mixer.SampleRate, BytesPerSecond = (uint)_mixer.SampleRate * 4,
            BlockAlign = 4, Bits = 16
        };
        int prepared = 0;
        uint size = (uint)sizeof(WaveHeader);
        var headers = stackalloc WaveHeader[count];
        short[] samples = new short[count * _block.Length];
        fixed (short* start = samples)
        {
            Check(WaveOpen(out nint output, uint.MaxValue, &format,
                ready.SafeWaitHandle.DangerousGetHandle(), 0, eventCallback), "open");
            try
            {
                for (int i = 0; i < count; ++i)
                {
                    headers[i] = new WaveHeader { Data = start + i * _block.Length, Length = (uint)_block.Length * 2 };
                    Check(Prepare(output, headers + i, size), "prepare");
                    ++prepared;
                }
                int index = 0, submitted = 0;
                while (!_stopping)
                {
                    WaveHeader* header = headers + index;
                    if (submitted >= count && (Volatile.Read(ref header->Flags) & done) == 0)
                    {
                        ready.WaitOne(25);
                        continue;
                    }
                    Fill(header->Data);
                    Check(WaveWrite(output, header, size), "write");
                    Interlocked.Add(ref _frames, _block.Length / 2);
                    if (submitted < count) submitted++;
                    index = (index + 1) % count;
                }
            }
            finally
            {
                uint result = WaveReset(output);
                for (int i = 0; i < prepared; i++)
                {
                    uint code = Unprepare(output, headers + i, size);
                    if (result == 0) result = code;
                }
                uint close = WaveClose(output);
                Check(result != 0 ? result : close, "close");
            }
        }
        static void Check(uint code, string operation)
        {
            if (code != 0) throw new IOException($"waveOut {operation} failed with status {code}.");
        }
    }

    private void LinuxPlayback()
    {
        // PulseAudio's simple API also works with the PipeWire Pulse server.
        var spec = new SampleSpec { Format = 3, Rate = (uint)_mixer.SampleRate, Channels = 2 };
        uint bytes = (uint)_block.Length * 2;
        var attr = new BufferAttributes { Limit = uint.MaxValue, Target = 4 * bytes,
            Prebuffer = uint.MaxValue, Minimum = bytes, Fragment = uint.MaxValue };
        int error = 0;
        nint stream = PulseNew(0, "Duxel.Game", 1, 0, "Stereo", &spec, 0, &attr, &error);
        if (stream == 0) throw new IOException($"Cannot open PulseAudio (error {error}).");
        try
        {
            short[] samples = new short[_block.Length];
            fixed (short* start = samples)
                while (!_stopping)
                {
                    Fill(start);
                    if (PulseWrite(stream, start, bytes, &error) < 0)
                        throw new IOException($"PulseAudio write failed (error {error}).");
                    Interlocked.Add(ref _frames, _block.Length / 2);
                }
        }
        finally { PulseFree(stream); }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct WaveFormat
    {
        public ushort Tag, Channels;
        public uint Rate, BytesPerSecond;
        public ushort BlockAlign, Bits, Extra;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WaveHeader
    {
        public short* Data;
        public uint Length, Recorded;
        public nuint User;
        public uint Flags, Loops;
        public nint Next;
        public nuint Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SampleSpec
    {
        public int Format;
        public uint Rate;
        public byte Channels;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BufferAttributes
    {
        public uint Limit, Target, Prebuffer, Minimum, Fragment;
    }

    private const string WinMm = "winmm.dll", Pulse = "libpulse-simple.so.0";
    [LibraryImport(WinMm, EntryPoint = "waveOutOpen")]
    private static partial uint WaveOpen(out nint output, uint id, WaveFormat* format, nint callback, nuint data, uint flags);
    [LibraryImport(WinMm, EntryPoint = "waveOutPrepareHeader")]
    private static partial uint Prepare(nint output, WaveHeader* header, uint size);
    [LibraryImport(WinMm, EntryPoint = "waveOutUnprepareHeader")]
    private static partial uint Unprepare(nint output, WaveHeader* header, uint size);
    [LibraryImport(WinMm, EntryPoint = "waveOutWrite")]
    private static partial uint WaveWrite(nint output, WaveHeader* header, uint size);
    [LibraryImport(WinMm, EntryPoint = "waveOutReset")]
    private static partial uint WaveReset(nint output);
    [LibraryImport(WinMm, EntryPoint = "waveOutClose")]
    private static partial uint WaveClose(nint output);
    [LibraryImport(Pulse, EntryPoint = "pa_simple_new", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint PulseNew(nint server, string name, int direction, nint device, string streamName,
        SampleSpec* spec, nint channelMap, BufferAttributes* attributes, int* error);
    [LibraryImport(Pulse, EntryPoint = "pa_simple_write")]
    private static partial int PulseWrite(nint stream, short* data, nuint count, int* error);
    [LibraryImport(Pulse, EntryPoint = "pa_simple_free")]
    private static partial void PulseFree(nint stream);
}
