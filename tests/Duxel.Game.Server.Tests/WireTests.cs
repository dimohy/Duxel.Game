using System.Buffers.Binary;
using Duxel.Game;

internal static class WireTests
{
    private sealed class Recorder : MemoryStream
    {
        public readonly List<int> Writes = [];
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default)
        {
            Writes.Add(buffer.Length);
            Write(buffer.Span);
            return default;
        }
    }

    internal static async Task Verify()
    {
        var random = new Random(5);
        foreach (int length in new[] { 0, 1, 60, 16383, 16384, 16385, 300000 })
            foreach (bool secret in new[] { false, true })
            {
                var body = new byte[length];
                random.NextBytes(body);
                var expected = new byte[5 + length];
                expected[0] = 9;
                BinaryPrimitives.WriteInt32LittleEndian(expected.AsSpan(1), length);
                body.CopyTo(expected, 5);
                using var stream = new Recorder();
                await GameWire.WriteAsync(stream, 9, body, default, secret);
                if (!stream.ToArray().AsSpan().SequenceEqual(expected)) throw new Exception($"Message bytes for {length}");
                int[] writes = length == 0 ? [5] : secret || length > 16384 ? [5, length] : [5 + length];
                if (!stream.Writes.SequenceEqual(writes)) throw new Exception($"Writes for {length}: {string.Join(", ", stream.Writes)}");
                stream.Position = 0;
                var (code, copy) = await GameWire.ReadAsync(stream, 512 * 1024, default);
                if (code != 9 || !copy.AsSpan().SequenceEqual(body)) throw new Exception($"Round trip for {length}");
            }
        Console.WriteLine("PASS unchanged message bytes, one write for small messages, separate secrets and large bodies");
    }
}
