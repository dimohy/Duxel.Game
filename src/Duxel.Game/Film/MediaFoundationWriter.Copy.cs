using Windows.Win32.Media.MediaFoundation;
using static Windows.Win32.PInvoke;
using static Windows.Win32.Media.MediaFoundation.MF_SOURCE_READER_CONSTANTS;
using static Windows.Win32.Media.MediaFoundation.MF_SOURCE_READER_FLAG;

namespace Duxel.Game;

internal sealed unsafe partial class MediaFoundationWriter
{
    private const uint VideoIndex = unchecked((uint)MF_SOURCE_READER_FIRST_VIDEO_STREAM);
    private bool _ended;

    private void OpenSource(string source)
    {
        IMFSourceReader* reader = null;
        fixed (char* path = source)
            MFCreateSourceReaderFromURL(path, null, &reader).ThrowOnFailure();
        _reader = reader;
        reader->SetStreamSelection(unchecked((uint)MF_SOURCE_READER_ALL_STREAMS), false);
        reader->SetStreamSelection(VideoIndex, true);

        IMFMediaType* native = null;
        reader->GetNativeMediaType(VideoIndex, 0, &native);
        try
        {
            var subtypeKey = MF_MT_SUBTYPE;
            var dimensions = MF_MT_FRAME_SIZE;
            Guid subtype;
            ulong size;
            native->GetGUID(&subtypeKey, &subtype);
            native->GetUINT64(&dimensions, &size);
            if (subtype != MFVideoFormat_H264 || size >> 32 != (uint)_format.Width || (uint)size != _format.Height)
                throw new InvalidDataException("Expected H.264 video with matching frame dimensions.");
            // Same compressed type on both sides. No transform, pixel conversion or video encoder.
            reader->SetCurrentMediaType(VideoIndex, null, native);
            uint stream;
            _sink->AddStream(native, &stream);
            _sink->SetInputMediaType(stream, native, null);
            _videoStream = stream;
        }
        finally { native->Release(); }
    }

    private IMFSample* ReadVideo()
    {
        while (!_ended)
        {
            uint flags;
            IMFSample* sample = null;
            _reader->ReadSample(VideoIndex, 0, null, &flags, null, &sample);
            var state = (MF_SOURCE_READER_FLAG)flags;
            if ((state & (MF_SOURCE_READERF_ERROR | MF_SOURCE_READERF_CURRENTMEDIATYPECHANGED |
                MF_SOURCE_READERF_NATIVEMEDIATYPECHANGED)) != 0)
            {
                if (sample != null) sample->Release();
                throw new InvalidDataException($"Video stream changed or failed: {state}.");
            }
            _ended = (state & MF_SOURCE_READERF_ENDOFSTREAM) != 0;
            if (sample != null) return sample;
        }
        return null;
    }

    internal void CopyVideo(int index)
    {
        var sample = ReadVideo();
        if (sample == null) throw new InvalidDataException("Source film ended early.");
        try
        {
            long timestamp, duration;
            sample->GetSampleTime(&timestamp);
            sample->GetSampleDuration(&duration);
            var time = _format.At(index);
            if (Math.Abs(timestamp - time.Timestamp) > TimeSpan.TicksPerMillisecond ||
                Math.Abs(duration - time.Duration) > TimeSpan.TicksPerMillisecond)
                throw new InvalidDataException($"Unexpected H.264 timestamp or duration ({timestamp}, {duration}) at frame {index}.");
            // Source Reader rounds individual sample durations to 100 ns. Recover the exact frame boundary.
            sample->SetSampleTime(time.Timestamp);
            sample->SetSampleDuration(time.Duration);
            _sink->WriteSample(_videoStream, sample);
        }
        finally { sample->Release(); }
    }

    internal void CheckVideoEnd()
    {
        var extra = ReadVideo();
        if (extra == null) return;
        extra->Release();
        throw new InvalidDataException("Source film has more video frames than the supplied timeline.");
    }
}
