using System.Buffers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Duxel.GameStudio.Projects;

/// <summary>Only the editor shows indentation. Store JSON tokens without layout whitespace.
/// String values and JSON numbers are copied from tokens, never trimmed or rounded.</summary>
internal static class FilmJsonText
{
    public static bool IsAsset(string file) => file.StartsWith("Film/Assets/", StringComparison.Ordinal) &&
        file.EndsWith(".json", StringComparison.OrdinalIgnoreCase);

    public static string ForEditor(ReadOnlyMemory<byte> source)
    {
        try { return ProjectFiles.Utf8.GetString(Format(source, true)); }
        catch (JsonException)
        {
            // A broken timeline must still open for repair. Do not save it as a valid document.
            return ProjectFiles.Utf8.GetString(source.Span).TrimStart('\uFEFF');
        }
    }

    public static byte[] Compact(ReadOnlyMemory<byte> source)
    {
        try { return Format(source, false); }
        catch (JsonException e) { throw new InvalidDataException($"Check the JSON. {e.Message}", e); }
    }

    private static byte[] Format(ReadOnlyMemory<byte> source, bool indent)
    {
        if (source.Span.StartsWith(Encoding.UTF8.Preamble)) source = source[Encoding.UTF8.Preamble.Length..];
        using var document = JsonDocument.Parse(source, new JsonDocumentOptions { AllowDuplicateProperties = false });
        var buffer = new ArrayBufferWriter<byte>(Math.Max(1, source.Length));
        using var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions
        {
            Indented = indent, NewLine = "\n", Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        });
        document.RootElement.WriteTo(writer);
        writer.Flush();
        return buffer.WrittenSpan.ToArray();
    }
}
