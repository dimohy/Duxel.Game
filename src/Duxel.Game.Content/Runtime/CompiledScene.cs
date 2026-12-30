using System.Text.Json;
using System.Text.Json.Serialization;

namespace Duxel.Game.Content;

/// <summary>The Studio compiler bakes a validated scene into the player.
/// The runtime reads it without reflection or editor dependencies.</summary>
public static class CompiledScene
{
    public static byte[] Encode(SceneDocument document) =>
        JsonSerializer.SerializeToUtf8Bytes(document.Validate(), SceneJson.Default.SceneDocument);

    public static SceneDocument Decode(ReadOnlySpan<byte> utf8) =>
        JsonSerializer.Deserialize(utf8, SceneJson.Default.SceneDocument)?.Validate()
            ?? throw new InvalidDataException("Missing compiled scene.");

    public static SceneDocument Decode(Stream stream) =>
        JsonSerializer.Deserialize(stream, SceneJson.Default.SceneDocument)?.Validate()
            ?? throw new InvalidDataException("Missing compiled scene.");
}

// Vector2 and Vector3 store their components in fields. Ignore derived matrices and other computed getters.
[JsonSourceGenerationOptions(IncludeFields = true, IgnoreReadOnlyProperties = true)]
[JsonSerializable(typeof(SceneDocument))]
internal partial class SceneJson : JsonSerializerContext;
