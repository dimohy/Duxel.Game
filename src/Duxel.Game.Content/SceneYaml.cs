using System.Collections.Immutable;
using System.Globalization;
using System.Numerics;
using System.Text;
using Duxel.Core;
using Duxel.Game.Content.Yaml;
using YamlDotNet.Core;

namespace Duxel.Game.Content;

/// <summary>Game data format. Uses Duxel's strict YAML reader, not reflection-based object construction.</summary>
public static class SceneYaml
{
    public static SceneDocument Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        try
        {
            var root = SceneReader.Parse(text);
            root.Allow("scene", "template", "duration", "entities");
            var nodes = root.Required("entities").List().Items.Select(ReadNode).ToImmutableArray();
            return new SceneDocument(root.Required("scene").Scalar().Text, nodes)
            {
                Template = root.Optional("template")?.Scalar().Text ?? "Canvas",
                Duration = root.Optional("duration") is { } duration ? Number(duration) : 4
            }.Validate();
        }
        catch (SceneFormatError error) { throw new InvalidDataException($"Line {error.Mark.Line}: {error.Message}", error); }
        catch (YamlException error) { throw new InvalidDataException($"Line {error.Start.Line}: {error.Message}", error); }
    }

    private static SceneNode ReadNode(SceneValue source)
    {
        var map = source.Map();
        map.Allow("name", "kind", "parent", "behavior", "transform", "sprite", "collider", "visible", "keys", "model", "sound");
        var sprite = map.Optional("sprite")?.Map();
        sprite?.Allow("texture", "size", "tint");
        var shape = map.Optional("collider")?.Map();
        shape?.Allow("size");
        var keys = ImmutableArray.CreateBuilder<PoseKey>();
        if (map.Optional("keys") is { } frames)
            foreach (var item in frames.List().Items)
            {
                var entry = item.Map();
                entry.Allow("time", "transform");
                keys.Add(new(Number(entry.Required("time")), ReadPose(entry.Required("transform").Map())));
            }
        return new(map.Required("name").Scalar().Text, map.Optional("kind")?.Scalar().Text ?? "Sprite",
            ReadPose(map.Optional("transform")?.Map()))
        {
            Parent = map.Optional("parent")?.Scalar().Text,
            Behavior = map.Optional("behavior")?.Scalar().Text,
            Model = map.Optional("model")?.Scalar().Text,
            Sound = map.Optional("sound")?.Scalar().Text,
            Texture = sprite?.Optional("texture")?.Scalar().Text,
            Tint = sprite?.Optional("tint") is { } tint ? Color(tint) : new(255, 255, 255),
            Size = sprite?.Optional("size") is { } size ? Pair(size) : new(32),
            Collider = shape == null ? null : Pair(shape.Required("size")),
            Keys = keys.ToImmutable(),
            Visible = map.Optional("visible")?.Scalar().Text switch
            {
                null or "true" => true, "false" => false, _ => throw new InvalidDataException("Expected true or false.")
            }
        };
    }

    private static float Number(SceneValue value) =>
        float.TryParse(value.Scalar().Text, NumberStyles.Float, CultureInfo.InvariantCulture, out float f) && float.IsFinite(f)
            ? f : throw new InvalidDataException($"Expected a finite number at line {value.Start.Line}.");

    private static Vector2 Pair(SceneValue source)
    {
        var items = source.List().Items;
        if (items.Count != 2) throw new InvalidDataException($"Expected two numbers at line {source.Start.Line}.");
        return new(Number(items[0]), Number(items[1]));
    }

    private static Vector3 Vector(SceneValue source, float z)
    {
        var items = source.List().Items;
        if (items.Count is not (2 or 3)) throw new InvalidDataException($"Expected two or three numbers at line {source.Start.Line}.");
        return new(Number(items[0]), Number(items[1]), items.Count == 2 ? z : Number(items[2]));
    }

    private static Pose ReadPose(SceneMapping? map)
    {
        map?.Allow("position", "rotation", "scale");
        return new(map?.Optional("position") is { } p ? Vector(p, 0) : Vector3.Zero,
            map?.Optional("rotation") is { } r ? r is SceneScalar ? new(0, 0, Number(r)) : Vector(r, 0) : Vector3.Zero,
            map?.Optional("scale") is { } s ? Vector(s, 1) : Vector3.One);
    }

    private static UiColor Color(SceneValue node)
    {
        var hex = node.Scalar().Text;
        if (hex.Length != 9 || hex[0] != '#' ||
            !uint.TryParse(hex.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var bits))
            throw new InvalidDataException("Expected a quoted #RRGGBBAA color.");
        return new(System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(bits));
    }

    private static string Quote(string text) => "'" + text.Replace("'", "''") + "'";
    private static string Vec(Vector3 v) => FormattableString.Invariant($"[{v.X:R}, {v.Y:R}, {v.Z:R}]");
    private static string Vec(Vector2 v) => FormattableString.Invariant($"[{v.X:R}, {v.Y:R}]");
    private static string Transform(Pose pose) =>
        $"{{ position: {Vec(pose.Position)}, rotation: {Vec(pose.Rotation)}, scale: {Vec(pose.Scale)} }}";

    public static string Write(SceneDocument scene)
    {
        scene.Validate();
        var output = new StringBuilder();
        output.AppendLine("scene: " + Quote(scene.Name));
        output.AppendLine("template: " + Quote(scene.Template));
        output.AppendLine("duration: " + scene.Duration.ToString("R", CultureInfo.InvariantCulture));
        output.AppendLine(scene.Entities.IsEmpty ? "entities: []" : "entities:");
        foreach (var n in scene.Entities)
        {
            output.AppendLine("  - name: " + Quote(n.Name));
            output.AppendLine("    kind: " + Quote(n.Kind));
            if (n.Parent != null) output.AppendLine("    parent: " + Quote(n.Parent));
            output.AppendLine("    transform: " + Transform(n.Transform));
            output.AppendLine("    sprite:");
            output.AppendLine("      size: " + Vec(n.Size));
            output.AppendLine($"      tint: '#{System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(n.Tint.Rgba):X8}'");
            if (n.Texture != null) output.AppendLine("      texture: " + Quote(n.Texture));
            if (n.Model != null) output.AppendLine("    model: " + Quote(n.Model));
            if (n.Sound != null) output.AppendLine("    sound: " + Quote(n.Sound));
            if (n.Behavior != null) output.AppendLine("    behavior: " + Quote(n.Behavior));
            if (n.Collider is { } collider) output.AppendLine("    collider: { size: " + Vec(collider) + " }");
            if (!n.Visible) output.AppendLine("    visible: false");
            if (!n.Keys.IsEmpty) output.AppendLine("    keys:");
            foreach (var key in n.Keys)
            {
                output.AppendLine("      - time: " + key.Time.ToString("R", CultureInfo.InvariantCulture));
                output.AppendLine("        transform: " + Transform(key.Pose));
            }
        }
        return output.ToString();
    }
}
