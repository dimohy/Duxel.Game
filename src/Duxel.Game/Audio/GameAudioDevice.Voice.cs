using System.Runtime.InteropServices;

namespace Duxel.Game;

public sealed unsafe partial class GameAudioDevice
{
    private readonly VoiceOutput? _voice;

    /// <summary>Open a lazy desktop voice device. No audio hardware is opened until used.</summary>
    public static IGameVoiceDevice CreateVoiceDevice() => new DesktopVoice();

    private sealed class DesktopVoice : IGameVoiceDevice
    {
        private readonly VoiceOutput _queue = new();
        private GameAudioDevice? _playback;
        private Capture? _capture;
        private MicrophoneState _state;
        public MicrophoneState Microphone => _capture?.State ?? _state;

        public Task<GameMicrophoneList> GetMicrophonesAsync() =>
            Task.FromResult(OperatingSystem.IsWindows() ? InputDevices() : new GameMicrophoneList([],MicrophoneState.Unavailable));

        public void SetMicrophone(bool enabled)
        {
            if (enabled) { StartMicrophone(""); return; }
            _capture?.Dispose();
            _capture = null;
            _state = MicrophoneState.Off;
        }

        public void StartMicrophone(string deviceId)
        {
            SetMicrophone(false);
            if (OperatingSystem.IsWindows()) _capture = new(deviceId);
            else _state = MicrophoneState.Unavailable;
        }

        public bool Read(short[] samples) => _capture?.Read(samples) == true;

        public void Play(int speaker, short[] samples)
        {
            if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) return;
            _queue.Push(speaker, samples);
            _playback ??= new(new AudioMixer(VoiceWire.Rate, 1), _queue);
        }

        public void Dispose()
        {
            try { SetMicrophone(false); }
            finally { _playback?.Dispose(); _playback = null; }
        }
    }

    // A small per-speaker jitter buffer. The output thread consumes 10 ms
    // stereo blocks and never waits for a packet or allocates on the audio path.
    private sealed class VoiceOutput
    {
        private sealed class Source
        {
            internal readonly short[] Ring = new short[VoiceWire.Samples * 5];
            internal int Cursor, Count, Delay;
            internal long Last;
        }

        private readonly Dictionary<int, Source> _active = [];
        internal void Push(int speaker, short[] samples)
        {
            lock (_active)
            {
                long now = Environment.TickCount64;
                if (!_active.TryGetValue(speaker, out var source))
                {
                    if (_active.Count >= VoiceWire.ReplyLimit)
                        _active.Remove(_active.MinBy(p => p.Value.Last).Key);
                    _active.Add(speaker, source = new());
                }
                source.Last = now;
                if (source.Count == 0) source.Delay = VoiceWire.Rate / 40;
                if (source.Count + samples.Length > source.Ring.Length)
                {
                    source.Cursor = (source.Cursor + VoiceWire.Samples) % source.Ring.Length;
                    source.Count -= VoiceWire.Samples;
                }
                int tail = (source.Cursor + source.Count) % source.Ring.Length;
                int first = Math.Min(source.Ring.Length - tail, samples.Length);
                samples.AsSpan(0, first).CopyTo(source.Ring.AsSpan(tail));
                samples.AsSpan(first).CopyTo(source.Ring);
                source.Count += samples.Length;
            }
        }

        internal void Fill(Span<float> stereo)
        {
            stereo.Clear();
            lock (_active)
            {
                foreach (var source in _active.Values)
                {
                    int start = Math.Min(source.Delay, stereo.Length / 2);
                    source.Delay -= start;
                    for (int i = start * 2; i < stereo.Length && source.Count > 0; i += 2)
                    {
                        float value = source.Ring[source.Cursor] / 32768f;
                        source.Cursor = (source.Cursor + 1) % source.Ring.Length;
                        source.Count--;
                        stereo[i] += value;
                        stereo[i + 1] += value;
                    }
                }
            }
            for (int i = 0; i < stereo.Length; ++i) stereo[i] = Math.Clamp(stereo[i], -1, 1);
        }
    }

    private sealed class Capture : IDisposable
    {
        private readonly string _deviceId;
        private readonly Thread _thread;
        private readonly AutoResetEvent _ready = new(false);
        private readonly Queue<short[]> _frames = new();
        private volatile bool _stop;
        internal volatile MicrophoneState State = MicrophoneState.Requesting;

        internal Capture(string deviceId)
        {
            _deviceId = deviceId;
            _thread = new Thread(Record) { IsBackground = true, Name = "Duxel microphone" };
            _thread.Start();
        }

        internal bool Read(short[] samples)
        {
            lock (_frames)
            {
                if (!_frames.TryDequeue(out var frame)) return false;
                frame.CopyTo(samples, 0);
                return true;
            }
        }

        private void Record()
        {
            try { WindowsCapture(); }
            catch (Exception ex) when (ex is IOException or DllNotFoundException or EntryPointNotFoundException)
            {
                State = MicrophoneState.Unavailable;
            }
        }

        private void WindowsCapture()
        {
            const int buffers = 4, samples = VoiceWire.Samples;
            const uint eventCallback = 0x50000, done = 1;
            uint size = (uint)sizeof(WaveHeader);
            var format = new WaveFormat
            {
                Tag = 1, Channels = 1, Rate = VoiceWire.Rate, BytesPerSecond = VoiceWire.Rate * 2,
                BlockAlign = 2, Bits = 16
            };
            int prepared = 0;
            var headers = stackalloc WaveHeader[buffers];
            var data = stackalloc short[samples * buffers];
            if (!TryInputIndex(_deviceId,out uint index)) { State = MicrophoneState.Unavailable; return; }
            uint result = OpenInput(out nint device, index, &format,
                _ready.SafeWaitHandle.DangerousGetHandle(), 0, eventCallback);
            if (result == 3) { State = MicrophoneState.Denied; return; } // MMSYSERR_NOTENABLED
            Check(result);
            try
            {
                for (int i = 0; i < buffers; ++i)
                {
                    headers[i] = new WaveHeader { Data = data + i * samples, Length = samples * 2 };
                    Check(PrepareInput(device, headers + i, size));
                    prepared++;
                    Check(AddInput(device, headers + i, size));
                }
                if (_stop) return;
                Check(StartInput(device));
                State = MicrophoneState.On;
                int next = 0;
                long last = Environment.TickCount64;
                while (!_stop)
                {
                    var header = headers + next;
                    if ((Volatile.Read(ref header->Flags) & done) == 0)
                    {
                        if (Environment.TickCount64 - last > 2000) { State = MicrophoneState.Interrupted; break; }
                        _ready.WaitOne(50);
                        continue;
                    }
                    last = Environment.TickCount64;
                    if (header->Recorded == samples * 2 && !_stop)
                    {
                        var frame = new ReadOnlySpan<short>(header->Data, samples).ToArray();
                        lock (_frames)
                        {
                            if (_frames.Count >= VoiceWire.UploadLimit) _frames.Dequeue();
                            _frames.Enqueue(frame);
                        }
                    }
                    header->Recorded = 0;
                    Check(AddInput(device, header, size));
                    next = (next + 1) % buffers;
                }
            }
            finally
            {
                uint error = ResetInput(device);
                for (int i = 0; i < prepared; ++i) error |= UnprepareInput(device, headers + i, size);
                error |= CloseInput(device);
                Check(error);
            }
            static void Check(uint status)
            {
                if (status != 0) throw new IOException($"waveIn failed with status {status}.");
            }
        }

        public void Dispose()
        {
            _stop = true;
            _ready.Set();
            if (!_thread.Join(TimeSpan.FromSeconds(3))) throw new TimeoutException("Microphone did not stop.");
            _ready.Dispose();
            lock (_frames) _frames.Clear();
        }
    }

    [LibraryImport(WinMm, EntryPoint = "waveInOpen")]
    private static partial uint OpenInput(out nint input, uint id, WaveFormat* format, nint callback, nuint data, uint flags);
    [LibraryImport(WinMm, EntryPoint = "waveInPrepareHeader")]
    private static partial uint PrepareInput(nint input, WaveHeader* header, uint size);
    [LibraryImport(WinMm, EntryPoint = "waveInUnprepareHeader")]
    private static partial uint UnprepareInput(nint input, WaveHeader* header, uint size);
    [LibraryImport(WinMm, EntryPoint = "waveInAddBuffer")]
    private static partial uint AddInput(nint input, WaveHeader* header, uint size);
    [LibraryImport(WinMm, EntryPoint = "waveInStart")]
    private static partial uint StartInput(nint input);
    [LibraryImport(WinMm, EntryPoint = "waveInReset")]
    private static partial uint ResetInput(nint input);
    [LibraryImport(WinMm, EntryPoint = "waveInClose")]
    private static partial uint CloseInput(nint input);
}
