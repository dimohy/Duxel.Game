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
            root.Allow("scene", "template", "duration", "effects", "entities");
            var nodes = root.Required("entities").List().Items.Select(ReadNode).ToImmutableArray();
            return new SceneDocument(root.Required("scene").Scalar().Text, nodes)
            {
                Template = root.Optional("template")?.Scalar().Text ?? "Canvas",
                Effects = ReadEffects(root.Optional("effects")?.Map()),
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

    private static SceneEffects ReadEffects(SceneMapping? map)
    {
        var d = SceneEffects.Default;
        if (map is null) return d;
        map.Allow("sunAngle", "sunIntensity", "ambient", "pointIntensity", "shadowStrength", "shadowResolution",
            "shadows", "postProcessing", "particles",
            "exposure", "saturation", "vignette", "glow", "particleCount", "particleSize", "particleSpeed", "night", "edgeShade");
        bool Enabled(string key, bool fallback) => map.Optional(key)?.Scalar().Text switch
        {
            null => fallback, "true" => true, "false" => false, _ => throw new InvalidDataException($"Expected true or false for {key}.")
        };
        float Get(string key, float fallback) => map.Optional(key) is { } value ? Number(value) : fallback;
        int Integer(string key, int fallback)
        {
            if (map.Optional(key) is not { } value) return fallback;
            return int.TryParse(value.Scalar().Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int result)
                ? result : throw new InvalidDataException($"Expected an integer for {key} at line {value.Start.Line}.");
        }
        return d with
        {
            Shadows = Enabled("shadows", d.Shadows), PostProcessing = Enabled("postProcessing", d.PostProcessing),
            Particles = Enabled("particles", d.Particles),
            SunAngle = Get("sunAngle", d.SunAngle), SunIntensity = Get("sunIntensity", d.SunIntensity),
            Ambient = Get("ambient", d.Ambient), PointIntensity = Get("pointIntensity", d.PointIntensity),
            ShadowStrength = Get("shadowStrength", d.ShadowStrength), ShadowResolution = Integer("shadowResolution", d.ShadowResolution),
            Post = new(Get("exposure", d.Post.Exposure), Get("saturation", d.Post.Saturation),
                Get("vignette", d.Post.Vignette), Get("glow", d.Post.Glow)),
            ParticleCount = Integer("particleCount", d.ParticleCount), ParticleSize = Get("particleSize", d.ParticleSize),
            ParticleSpeed = Get("particleSpeed", d.ParticleSpeed), Night = Get("night", d.Night), EdgeShade = Get("edgeShade", d.EdgeShade)
        };
    }

    private static void WriteEffects(StringBuilder output, SceneEffects effects)
    {
        var d = SceneEffects.Default;
        if (effects == d) return;
        output.AppendLine("effects:");
        if (!effects.Shadows) output.AppendLine("  shadows: false");
        if (!effects.PostProcessing) output.AppendLine("  postProcessing: false");
        if (!effects.Particles) output.AppendLine("  particles: false");
        void Write(string key, float value, float baseline)
        {
            if (value != baseline) output.Append("  ").Append(key).Append(": ").AppendLine(value.ToString("R", CultureInfo.InvariantCulture));
        }
        Write("sunAngle", effects.SunAngle, d.SunAngle);
        Write("sunIntensity", effects.SunIntensity, d.SunIntensity);
        Write("ambient", effects.Ambient, d.Ambient);
        Write("pointIntensity", effects.PointIntensity, d.PointIntensity);
        Write("shadowStrength", effects.ShadowStrength, d.ShadowStrength);
        Write("shadowResolution", effects.ShadowResolution, d.ShadowResolution);
        Write("exposure", effects.Post.Exposure, d.Post.Exposure);
        Write("saturation", effects.Post.Saturation, d.Post.Saturation);
        Write("vignette", effects.Post.Vignette, d.Post.Vignette);
        Write("glow", effects.Post.Glow, d.Post.Glow);
        Write("particleCount", effects.ParticleCount, d.ParticleCount);
        Write("particleSize", effects.ParticleSize, d.ParticleSize);
        Write("particleSpeed", effects.ParticleSpeed, d.ParticleSpeed);
        Write("night", effects.Night, d.Night);
        Write("edgeShade", effects.EdgeShade, d.EdgeShade);
    }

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
        WriteEffects(output, scene.Effects);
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
