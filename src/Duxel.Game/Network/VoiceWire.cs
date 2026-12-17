using System.Buffers.Binary;

namespace Duxel.Game;

// Carried inside one authenticated game command. No player id or coordinates
// supplied by a microphone are accepted. All times are monotonic milliseconds.
internal static class VoiceWire
{
    internal const int Rate = 16000, Duration = 40, Samples = Rate * Duration / 1000;
    internal const int PacketLimit = 200, UploadLimit = 4, ReplyLimit = 48;
    internal const int MaxAge = 200;
    // Poll = empty. Mute = {0}. Upload = one to four [length, Opus packet] pairs.
    // Delivery = [speaker:4, sequence:4, linear level:1, length:1, Opus packet] pairs.
    internal const int Header = 10;

    internal static int Count(ReadOnlySpan<byte> body)
    {
        if (body.Length > UploadLimit * (PacketLimit + 1)) return -1;
        int count = 0;
        while (!body.IsEmpty)
        {
            int length = body[0];
            if (length is 0 or > PacketLimit || body.Length <= length || ++count > UploadLimit) return -1;
            body = body[(length + 1)..];
        }
        return count;
    }

    internal static void Write(Span<byte> output, int speaker, uint sequence, byte level, ReadOnlySpan<byte> packet)
    {
        BinaryPrimitives.WriteInt32LittleEndian(output, speaker);
        BinaryPrimitives.WriteUInt32LittleEndian(output[4..], sequence);
        output[8] = level;
        output[9] = checked((byte)packet.Length);
        packet.CopyTo(output[Header..]);
    }
}
