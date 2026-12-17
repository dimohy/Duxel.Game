using Windows.Win32.Media.MediaFoundation;
using Windows.Win32.System.Com;
using static Windows.Win32.PInvoke;

namespace Duxel.Game;

/// <summary>Synchronous, single-threaded lifetime. All buffers submitted to the sink are owned by MF.</summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows6.2")]
internal sealed unsafe partial class MediaFoundationWriter : IDisposable
{
    private readonly FilmFormat _format;
    private readonly int _start;
    private readonly bool _audio;
    private IMFSinkWriter* _sink;
    private IMFSourceReader* _reader;
    private uint _videoStream, _audioStream;
    private bool _started, _com;

    internal MediaFoundationWriter(string path, FilmFormat format, FilmMp4Options options, string? source, int start)
    {
        _format = format;
        _start = start;
        _audio = options.IncludeAudio;
        try
        {
            CoInitializeEx(null, Thread.CurrentThread.GetApartmentState() == ApartmentState.STA ?
                COINIT.COINIT_APARTMENTTHREADED : COINIT.COINIT_MULTITHREADED).ThrowOnFailure();
            _com = true;
            MFStartup(MF_VERSION, MFSTARTUP_FULL).ThrowOnFailure();
            _started = true;

            // Keep the sink's default backpressure: a slow encoder must block the producer.
            IMFSinkWriter* writer = null;
            fixed (char* file = path)
                MFCreateSinkWriterFromURL(file, null, null, &writer).ThrowOnFailure();
            _sink = writer;

            if (source == null) ConfigureVideo(options);
            else OpenSource(source);
            if (_audio) ConfigureAudio();
            _sink->BeginWriting();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private static void Set(IMFMediaType* media, Guid key, Guid value) => media->SetGUID(&key, &value);
    private static void Set(IMFMediaType* media, Guid key, uint value) => media->SetUINT32(&key, value);
    private static void Pair(IMFMediaType* media, Guid key, int high, int low) =>
        media->SetUINT64(&key, ((ulong)(uint)high << 32) | (uint)low);

    private void VideoFormat(IMFMediaType* media, Guid subtype)
    {
        Set(media, MF_MT_MAJOR_TYPE, MFMediaType_Video);
        Set(media, MF_MT_SUBTYPE, subtype);
        Set(media, MF_MT_INTERLACE_MODE, (uint)MFVideoInterlaceMode.MFVideoInterlace_Progressive);
        Pair(media, MF_MT_FRAME_SIZE, _format.Width, _format.Height);
        Pair(media, MF_MT_FRAME_RATE, _format.FrameRate, 1);
        Pair(media, MF_MT_PIXEL_ASPECT_RATIO, 1, 1);
        Set(media, MF_MT_YUV_MATRIX, (uint)MFVideoTransferMatrix.MFVideoTransferMatrix_BT709);
        Set(media, MF_MT_VIDEO_PRIMARIES, (uint)MFVideoPrimaries.MFVideoPrimaries_BT709);
        Set(media, MF_MT_TRANSFER_FUNCTION, (uint)MFVideoTransferFunction.MFVideoTransFunc_709);
        Set(media, MF_MT_VIDEO_NOMINAL_RANGE, (uint)MFNominalRange.MFNominalRange_16_235);
    }

    // codecapi.h property keys. Win32 metadata describes these GUIDs as COM classes, not constants.
    private static readonly Guid CODECAPI_AVEncCommonRateControlMode = new("1C0608E9-370C-4710-8A58-CB6181C42423");
    private static readonly Guid CODECAPI_AVEncCommonQuality = new("FCBF57A3-7EA5-4B0C-9644-69B40C39C391");
    private static readonly Guid CODECAPI_AVEncMPVGOPSize = new("95F31B26-95A4-41AA-9303-246A7FC6EEF1");

    private void ConfigureVideo(FilmMp4Options options)
    {
        IMFMediaType* encoded = null;
        IMFMediaType* input = null;
        IMFAttributes* settings = null;
        try
        {
            MFCreateMediaType(&encoded).ThrowOnFailure();
            VideoFormat(encoded, MFVideoFormat_H264);
            Set(encoded, MF_MT_AVG_BITRATE, (uint)options.VideoBitrate);
            Set(encoded, MF_MT_MPEG2_PROFILE, 100); // H.264 High
            uint stream;
            _sink->AddStream(encoded, &stream);
            _videoStream = stream;

            MFCreateMediaType(&input).ThrowOnFailure();
            VideoFormat(input, MFVideoFormat_NV12);
            Set(input, MF_MT_DEFAULT_STRIDE, (uint)_format.Width);
            // A presentation delay of one B-frame would move picture zero past the beginning of the narration.
            MFCreateAttributes(&settings, 4).ThrowOnFailure();
            Guid latency = MF_LOW_LATENCY;
            settings->SetUINT32(&latency, 1);
            if (options.Quality is int quality)
            {
                Guid rate = CODECAPI_AVEncCommonRateControlMode, level = CODECAPI_AVEncCommonQuality;
                settings->SetUINT32(&rate, (uint)eAVEncCommonRateControlMode.eAVEncCommonRateControlMode_Quality);
                settings->SetUINT32(&level, (uint)quality);
            }
            if (options.KeyFrameInterval is int frames)
            {
                Guid interval = CODECAPI_AVEncMPVGOPSize;
                settings->SetUINT32(&interval, (uint)frames);
            }
            _sink->SetInputMediaType(stream, input, settings);
        }
        finally
        {
            if (settings != null) settings->Release();
            if (encoded != null) encoded->Release();
            if (input != null) input->Release();
        }
    }

    private static void AudioFormat(IMFMediaType* media, Guid subtype, uint bytesPerSecond)
    {
        Set(media, MF_MT_MAJOR_TYPE, MFMediaType_Audio);
        Set(media, MF_MT_SUBTYPE, subtype);
        Set(media, MF_MT_AUDIO_NUM_CHANNELS, 2);
        Set(media, MF_MT_AUDIO_SAMPLES_PER_SECOND, FilmFormat.SampleRate);
        Set(media, MF_MT_AUDIO_BITS_PER_SAMPLE, 16);
        Set(media, MF_MT_AUDIO_AVG_BYTES_PER_SECOND, bytesPerSecond);
    }

    private void ConfigureAudio()
    {
        IMFMediaType* encoded = null;
        IMFMediaType* input = null;
        try
        {
            MFCreateMediaType(&encoded).ThrowOnFailure();
            AudioFormat(encoded, MFAudioFormat_AAC, 24000);
            Set(encoded, MF_MT_AAC_PAYLOAD_TYPE, 0);
            uint stream;
            _sink->AddStream(encoded, &stream);
            _audioStream = stream;
            MFCreateMediaType(&input).ThrowOnFailure();
            AudioFormat(input, MFAudioFormat_PCM, FilmFormat.SampleRate * 4);
            Set(input, MF_MT_AUDIO_BLOCK_ALIGNMENT, 4);
            _sink->SetInputMediaType(stream, input, null);
        }
        finally
        {
            if (encoded != null) encoded->Release();
            if (input != null) input->Release();
        }
    }

    public void Write(FilmFrame frame)
    {
        int index = frame.Time.Index - _start;
        long start = _format.TimestampAt(index);
        long duration = _format.TimestampAt(index + 1) - start;
        Submit(_videoStream, start, duration, frame.Image.RgbaPixels, default);
        if (_audio) WriteAudio(frame.Time, frame.Stereo);
    }

    internal void WriteAudio(FilmTime time, ReadOnlySpan<float> stereo)
    {
        static long Pts(long sample) => sample / FilmFormat.SampleRate * TimeSpan.TicksPerSecond +
            sample % FilmFormat.SampleRate * TimeSpan.TicksPerSecond / FilmFormat.SampleRate;
        long first = time.FirstSample - _format.AudioAt(_start);
        long t = Pts(first);
        Submit(_audioStream, t, Pts(first + time.SampleCount) - t, default, stereo);
    }

    private void Submit(uint stream, long start, long duration, ReadOnlySpan<byte> pixels, ReadOnlySpan<float> stereo)
    {
        int size = pixels.IsEmpty ? stereo.Length * 2 : (pixels.Length / 4) * 3 / 2;
        IMFMediaBuffer* buffer = null;
        IMFSample* sample = null;
        try
        {
            MFCreateMemoryBuffer((uint)size, &buffer).ThrowOnFailure();
            byte* bytes;
            buffer->Lock(&bytes, null, null);
            try
            {
                if (!pixels.IsEmpty) ToNv12(pixels, new Span<byte>(bytes, size), _format.Width, _format.Height);
                else
                {
                    var pcm = new Span<short>(bytes, stereo.Length);
                    for (int i = 0; i < stereo.Length; i++)
                        pcm[i] = (short)Math.Clamp(MathF.Round(stereo[i] * 32768), short.MinValue, short.MaxValue);
                }
            }
            finally { buffer->Unlock(); }
            buffer->SetCurrentLength((uint)size);
            MFCreateSample(&sample).ThrowOnFailure();
            sample->AddBuffer(buffer);
            sample->SetSampleTime(start);
            sample->SetSampleDuration(duration);
            _sink->WriteSample(stream, sample);
        }
        finally
        {
            if (sample != null) sample->Release();
            if (buffer != null) buffer->Release();
        }
    }

    // BT.709 limited-range Y' (16..235), followed by interleaved Cb/Cr (16..240) averaged over 2x2 pixels.
    private static void ToNv12(ReadOnlySpan<byte> rgba, Span<byte> nv12, int width, int height)
    {
        int uv = width * height;
        for (int y = 0; y < height; y += 2)
        for (int x = 0; x < width; x += 2)
        {
            int r = 0, g = 0, b = 0;
            for (int row = 0; row < 2; ++row)
            {
                int top = (y + row) * width + x;
                for (int j = top; j < top + 2; ++j)
                {
                    int i = j * 4;
                    int red = rgba[i], green = rgba[i + 1], blue = rgba[i + 2];
                    nv12[j] = (byte)(16 + ((11966 * red + 40254 * green + 4064 * blue + 32768) >> 16));
                    r += red;
                    g += green;
                    b += blue;
                }
            }
            nv12[uv++] = (byte)(128 + ((-6596 * r - 22189 * g + 28785 * b + 131072) >> 18));
            nv12[uv++] = (byte)(128 + ((28785 * r - 26145 * g - 2640 * b + 131072) >> 18));
        }
    }

    public void Finish() => _sink->Finalize();

    public void Dispose()
    {
        if (_reader != null) { _reader->Release(); _reader = null; }
        if (_sink != null) { _sink->Release(); _sink = null; }
        if (_started) { MFShutdown(); _started = false; }
        if (_com) { CoUninitialize(); _com = false; }
    }
}
