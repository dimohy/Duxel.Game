using System.Buffers;
using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Duxel.Game.Content;

/// <summary>
/// Offline compression for self-contained glTF 2.0 binary models. Keeps vertex precision, triangle
/// order, skin weights and animation samples intact. GltfModel.Read expands this profile automatically.
/// </summary>
public static class GltfMeshCompression
{
    private const string Extension = "EXT_meshopt_compression";
    private const uint Glb = 0x46546c67, Json = 0x4e4f534a, Bin = 0x004e4942;
    private const int MaxBytes = 256 * 1024 * 1024;
    private static int Align(int size) => (size + 3) & ~3;

    /// <summary>Compresses attribute and index views in a GLB with one embedded buffer.</summary>
    public static byte[] PackGlb(ReadOnlySpan<byte> source)
    {
        var root = ReadDocument(source, out var binary);
        if (Contains(root, "extensionsUsed") || Contains(root, "extensionsRequired"))
            throw new InvalidDataException("The model already declares meshopt compression.");
        var buffers = Array(root, "buffers");
        if (buffers.Count != 1) throw new NotSupportedException("Supply one embedded GLB buffer.");
        var views = Array(root, "bufferViews");
        int[] strides = FindStrides(root, views.Count);
        using var packed = new MemoryStream();
        int compressed = 0;
        for (int i = 0; i < views.Count; i++)
        {
            var view = Object(views[i]);
            if (Number(view, "buffer") != 0 || view["extensions"]?[Extension] != null)
                throw new InvalidDataException("Unexpected GLB buffer binding.");
            var bytes = Slice(binary, view);
            int stride = Optional(view, "byteStride", strides[i]);
            bool indices = Optional(view, "target", 0) == 34963;
            int start = (int)packed.Position;
            bool canPack = (indices ? stride is 2 or 4 : ValidStride(stride)) && bytes.Length % stride == 0;
            if (canPack)
            {
                if (indices) MeshoptStream.PackSequence(bytes, stride, packed);
                else MeshoptStream.PackAttributes(bytes, stride, packed);
            }
            int length = (int)packed.Position - start;
            if (!canPack || length >= bytes.Length)
            {
                // Leave images, unusual accessors and incompressible views readable as ordinary data.
                packed.SetLength(start);
                packed.Position = start;
                view["byteOffset"] = start;
                packed.Write(bytes);
            }
            else
            {
                view["buffer"] = 1;
                var extensions = (view["extensions"] ??= new JsonObject()).AsObject();
                extensions[Extension] = new JsonObject
                {
                    ["buffer"] = 0, ["byteOffset"] = start, ["byteLength"] = length,
                    ["byteStride"] = stride, ["count"] = bytes.Length / stride,
                    ["mode"] = indices ? "INDICES" : "ATTRIBUTES"
                };
                compressed++;
            }
            while (packed.Position % 4 != 0) packed.WriteByte(0);
            if (packed.Length > MaxBytes) throw new InvalidDataException("Packed model exceeds the GLB budget.");
        }
        if (compressed == 0) throw new InvalidDataException("No compressible attribute or index views.");
        foreach (var name in new[] { "extensionsUsed", "extensionsRequired" })
            (root[name] ??= new JsonArray()).AsArray().Add(JsonValue.Create(Extension));
        buffers.Add(new JsonObject
        {
            ["byteLength"] = binary.Length,
            ["extensions"] = new JsonObject { [Extension] = new JsonObject { ["fallback"] = true } }
        });
        return Write(root, packed.GetBuffer().AsSpan(0, (int)packed.Length));
    }

    private static int[] FindStrides(JsonObject root, int count)
    {
        int[] result = new int[count];
        foreach (var entry in Array(root, "accessors"))
        {
            var a = Object(entry);
            if (a["bufferView"] == null) continue;
            int index = Number(a, "bufferView");
            if (index >= count) throw new InvalidDataException("Invalid accessor buffer view.");
            int components = a["type"]?.GetValue<string>() switch
            {
                "SCALAR" => 1, "VEC2" => 2, "VEC3" => 3, "VEC4" or "MAT2" => 4,
                "MAT3" => 9, "MAT4" => 16, _ => 0
            };
            int bytes = Number(a, "componentType") switch
            {
                5120 or 5121 => 1, 5122 or 5123 => 2, 5125 or 5126 => 4, _ => 0
            };
            int stride = components * bytes;
            result[index] = result[index] == 0 || result[index] == stride ? stride : -1;
        }
        return result;
    }

    /// <summary>Expands the lossless EXT_meshopt_compression profile emitted by PackGlb.</summary>
    public static byte[] UnpackGlb(ReadOnlySpan<byte> source)
    {
        var root = ReadDocument(source, out var binary);
        return Unpack(root, binary);
    }

    private readonly record struct ViewRange(int Start, int Length, int Size, int Stride, bool Indices);

    private static byte[] Unpack(JsonObject root, ReadOnlySpan<byte> binary)
    {
        var buffers = Array(root, "buffers");
        if (buffers.Count != 2 || !Contains(root, "extensionsRequired") || !Contains(root, "extensionsUsed"))
            throw new NotSupportedException("Expected one embedded data buffer and one meshopt placeholder.");
        var placeholder = Object(buffers[1]);
        if (placeholder["uri"] != null || placeholder["extensions"]?[Extension]?["fallback"]?.GetValue<bool>() == false)
            throw new InvalidDataException("Missing meshopt placeholder.");
        var views = Array(root, "bufferViews");
        int declared = Number(placeholder, "byteLength");
        int total = 0;
        var ranges = new ViewRange[views.Count];
        for (int i = 0; i < views.Count; i++)
        {
            var view = Object(views[i]);
            int size = Number(view, "byteLength");
            if (size == 0 || size > MaxBytes - total) throw new InvalidDataException("Expanded GLB exceeds its size limit.");
            var packed = view["extensions"]?[Extension] as JsonObject;
            var range = packed ?? view;
            var data = Slice(binary, range);
            int stride = 0;
            bool indices = false;
            if (packed is null)
            {
                if (Number(view, "buffer") != 0) throw new InvalidDataException("Unbound placeholder view.");
            }
            else
            {
                stride = Number(packed, "byteStride");
                int count = Number(packed, "count");
                if (Number(view, "buffer") != 1 || Number(packed, "buffer") != 0 ||
                    Optional(view, "byteOffset", 0) > declared - size || Optional(view, "byteStride", stride) != stride ||
                    (long)count * stride != size || (long)data.Length * 64 < size)
                    throw new InvalidDataException("Inconsistent meshopt view.");
                if ((packed["filter"]?.GetValue<string>() ?? "NONE") != "NONE")
                    throw new NotSupportedException("Filtered meshopt attributes are not supported.");
                switch (packed["mode"]?.GetValue<string>())
                {
                    case "ATTRIBUTES" when ValidStride(stride): break;
                    case "INDICES" when stride is 2 or 4: indices = true; break;
                    default: throw new NotSupportedException("Expected lossless ATTRIBUTES or INDICES.");
                }
                var extensions = view["extensions"]!.AsObject();
                extensions.Remove(Extension);
                if (extensions.Count == 0) view.Remove("extensions");
            }
            ranges[i] = new(Optional(range, "byteOffset", 0), data.Length, size, stride, indices);
            view["byteOffset"] = total;
            view["buffer"] = 0;
            total += Align(size);
        }
        buffers.RemoveAt(1);
        foreach (var name in new[] { "extensionsRequired", "extensionsUsed" })
        {
            var list = Array(root, name);
            for (int i = list.Count - 1; i >= 0; i--)
                if (list[i]?.GetValue<string>() == Extension) list.RemoveAt(i);
            if (list.Count == 0) root.Remove(name);
        }
        // Decode straight into the final GLB. Keep only the compressed and expanded buffers alive.
        var result = CreateContainer(root, total, out int offset);
        foreach (var range in ranges)
        {
            var input = binary.Slice(range.Start, range.Length);
            var output = result.AsSpan(offset, range.Size);
            if (range.Stride == 0) input.CopyTo(output);
            else if (range.Indices) MeshoptStream.Sequence(input, output, range.Stride);
            else MeshoptStream.Attributes(input, output, range.Stride);
            offset += Align(range.Size);
        }
        return result;
    }

    // Only read the GLB header and JSON for ordinary files. A seekable caller keeps its position.
    internal static MemoryStream? ExpandIfNeeded(Stream input)
    {
        if (!input.CanSeek)
        {
            using var copy = new MemoryStream();
            byte[] transfer = ArrayPool<byte>.Shared.Rent(81920);
            try
            {
                int read;
                while ((read = input.Read(transfer)) != 0)
                {
                    if (copy.Length > MaxBytes - read) throw new InvalidDataException("Model exceeds the stream budget.");
                    copy.Write(transfer, 0, read);
                }
            }
            finally { ArrayPool<byte>.Shared.Return(transfer); }
            copy.Position = 0;
            return ExpandIfNeeded(copy) ?? new MemoryStream(copy.GetBuffer(), 0, (int)copy.Length, writable: false);
        }

        long initial = input.Position;
        long length = input.Length - initial;
        if (length < 28 || length > MaxBytes) return null;
        Span<byte> header = stackalloc byte[20];
        try
        {
            input.ReadExactly(header);
            if (UInt(header) != Glb || UInt(header[16..]) != Json || UInt(header[12..]) > length - 28) return null;
            int size = (int)UInt(header[12..]);
            ArraySegment<byte> segment = default;
            bool direct = input is MemoryStream stream && stream.TryGetBuffer(out segment);
            byte[]? rent = direct ? null : ArrayPool<byte>.Shared.Rent(size);
            JsonObject root;
            try
            {
                var json = direct ? segment.AsSpan((int)initial + 20, size) : rent.AsSpan(0, size);
                if (!direct) input.ReadExactly(json);
                if (json.IndexOf("EXT_meshopt_compression"u8) < 0) return null;
                root = Object(JsonNode.Parse(json));
                if (!Contains(root, "extensionsRequired")) return null;
            }
            finally { if (rent is not null) ArrayPool<byte>.Shared.Return(rent); }
            if (direct) return Expand(segment.AsSpan((int)initial), root);
            input.Position = initial;
            byte[] data = GC.AllocateUninitializedArray<byte>((int)length);
            input.ReadExactly(data);
            return Expand(data, root);
        }
        finally { input.Position = initial; }

        static MemoryStream Expand(ReadOnlySpan<byte> data, JsonObject document)
        {
            ReadDocument(data, out var binary, document);
            return new MemoryStream(Unpack(document, binary), writable: false);
        }
    }

    private static JsonObject ReadDocument(ReadOnlySpan<byte> input, out ReadOnlySpan<byte> binary, JsonObject? parsed = null)
    {
        if (input.Length is < 28 or > MaxBytes || UInt(input) != Glb || UInt(input[4..]) != 2 ||
            UInt(input[8..]) != input.Length || UInt(input[16..]) != Json || UInt(input[12..]) > input.Length - 28)
            throw new InvalidDataException("Invalid glTF 2 binary container.");
        int json = (int)UInt(input[12..]);
        var chunk = input[(20 + json)..];
        if ((json & 3) != 0 || UInt(chunk[4..]) != Bin || UInt(chunk) != chunk.Length - 8)
            throw new InvalidDataException("Expected one embedded BIN chunk.");
        var root = parsed ?? Object(JsonNode.Parse(input.Slice(20, json)));
        var buffers = Array(root, "buffers");
        if (buffers.Count == 0) throw new InvalidDataException("Missing model buffer.");
        var buffer = Object(buffers[0]);
        int size = Number(buffer, "byteLength");
        if (buffer["uri"] != null || size > MaxBytes || Align(size) != chunk.Length - 8)
            throw new InvalidDataException("Invalid embedded buffer size.");
        binary = chunk.Slice(8, size);
        return root;
    }

    private static byte[] Write(JsonObject root, ReadOnlySpan<byte> bytes)
    {
        var data = CreateContainer(root, bytes.Length, out int offset);
        bytes.CopyTo(data.AsSpan(offset));
        return data;
    }

    private static byte[] CreateContainer(JsonObject root, int length, out int payloadOffset)
    {
        Object(Array(root, "buffers")[0])["byteLength"] = length;
        var json = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(json)) root.WriteTo(writer);
        int offset = Align(json.WrittenCount) + 20;
        if (offset > MaxBytes - 8 - Align(length)) throw new InvalidDataException("GLB too large.");
        byte[] data = new byte[offset + 8 + Align(length)];
        Put(data, Glb); Put(data.AsSpan(4), 2);
        Put(data.AsSpan(8), (uint)data.Length);
        Put(data.AsSpan(12), (uint)(offset - 20)); Put(data.AsSpan(16), Json);
        json.WrittenSpan.CopyTo(data.AsSpan(20));
        data.AsSpan(20 + json.WrittenCount, offset - 20 - json.WrittenCount).Fill(0x20);
        Put(data.AsSpan(offset), (uint)Align(length)); Put(data.AsSpan(offset + 4), Bin);
        payloadOffset = offset + 8;
        return data;
    }

    private static bool Contains(JsonObject root, string name) =>
        root[name] is JsonArray list && list.Any(n => n?.GetValue<string>() == Extension);
    private static bool ValidStride(int n) => n is >= 4 and <= 256 && (n & 3) == 0;
    private static uint UInt(ReadOnlySpan<byte> data) => BinaryPrimitives.ReadUInt32LittleEndian(data);
    private static void Put(Span<byte> output, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(output, value);
    private static JsonObject Object(JsonNode? node) => node as JsonObject ?? throw new InvalidDataException("Expected a glTF object.");
    private static JsonArray Array(JsonObject root, string name) =>
        root[name] as JsonArray ?? throw new InvalidDataException($"Expected glTF array '{name}'.");
    private static int Optional(JsonObject obj, string key, int fallback) => obj.ContainsKey(key) ? Number(obj, key) : fallback;
    private static int Number(JsonObject obj, string key) =>
        obj[key] is JsonValue v && v.TryGetValue<int>(out int n) && n >= 0 ? n : throw new InvalidDataException($"Invalid glTF '{key}'.");
    private static ReadOnlySpan<byte> Slice(ReadOnlySpan<byte> buffer, JsonObject view)
    {
        int start = Optional(view, "byteOffset", 0), size = Number(view, "byteLength");
        if (size == 0 || start > buffer.Length - size) throw new InvalidDataException("Buffer view is out of range.");
        return buffer.Slice(start, size);
    }
}
