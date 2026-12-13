// Adapted from Duxel's strict DslYaml reader for game scenes (Apache-2.0).
using YamlDotNet.Core;
using YamlDotNet.Core.Events;

namespace Duxel.Game.Content.Yaml;

internal abstract record SceneValue(Mark Start)
{
    internal SceneMapping Map() => this as SceneMapping ?? throw new SceneFormatError(Start, "Expected a mapping.");
    internal SceneSequence List() => this as SceneSequence ?? throw new SceneFormatError(Start, "Expected a sequence.");
    internal SceneScalar Scalar() => this as SceneScalar ?? throw new SceneFormatError(Start, "Expected a scalar value.");
}

internal sealed record SceneScalar(string Text, bool Plain, Mark Start) : SceneValue(Start);
internal sealed record SceneSequence(IReadOnlyList<SceneValue> Items, Mark Start) : SceneValue(Start);
internal sealed record SceneMapping(IReadOnlyDictionary<string, SceneEntry> Items, Mark Start) : SceneValue(Start)
{
    internal SceneValue Required(string name) => Optional(name)
        ?? throw new SceneFormatError(Start, "Missing '{0}'.", name);

    internal SceneValue? Optional(string name) => Items.TryGetValue(name, out var entry) ? entry.Value : null;

    internal void Allow(params string[] names)
    {
        foreach (var entry in Items.Values)
        {
            if (!names.Contains(entry.Key.Text))
                throw new SceneFormatError(entry.Key.Start, "Unknown property '{0}'.", entry.Key.Text);
        }
    }
}

internal sealed record SceneEntry(SceneScalar Key, SceneValue Value);

internal sealed class SceneFormatError(Mark mark, string message) : Exception(message)
{
    internal Mark Mark { get; } = mark;
    internal SceneFormatError(Mark mark, string template, string name)
        : this(mark, string.Format(System.Globalization.CultureInfo.InvariantCulture, template, name))
        { }
}

internal static class SceneReader
{
    internal static SceneMapping Parse(string text)
    {
        var parser = new Parser(new StringReader(text));
        parser.Consume<StreamStart>();
        parser.Consume<DocumentStart>();
        var result = Read(parser, 0).Map();
        parser.Consume<DocumentEnd>();
        parser.Consume<StreamEnd>();
        return result;
    }

    private static SceneValue Read(IParser parser, int depth)
    {
        var current = parser.Current!;
        if (depth > 64)
            throw new SceneFormatError(current.Start, "The scene exceeds the maximum YAML nesting depth.");
        if (current is NodeEvent node && (!node.Anchor.IsEmpty || !node.Tag.IsEmpty) || current is AnchorAlias)
            throw new SceneFormatError(current.Start, "YAML anchors, aliases and explicit tags are unsupported.");
        switch (current)
        {
            case Scalar scalar:
                parser.Consume<Scalar>();
                return new SceneScalar(scalar.Value, scalar.Style == ScalarStyle.Plain, scalar.Start);
            case MappingStart map:
                parser.Consume<MappingStart>();
                var entries = new Dictionary<string, SceneEntry>(StringComparer.Ordinal);
                while (!parser.TryConsume<MappingEnd>(out _))
                {
                    var key = Read(parser, depth + 1).Scalar();
                    if (entries.ContainsKey(key.Text))
                        throw new SceneFormatError(key.Start, "Duplicate key '{0}'.", key.Text);
                    entries.Add(key.Text, new(key, Read(parser, depth + 1)));
                }
                return new SceneMapping(entries, map.Start);
            case SequenceStart sequence:
                parser.Consume<SequenceStart>();
                var items = new List<SceneValue>();
                while (!parser.TryConsume<SequenceEnd>(out _))
                    items.Add(Read(parser, depth + 1));
                return new SceneSequence(items, sequence.Start);
            default:
                throw new SceneFormatError(current.Start, "Expected a YAML value.");
        }
    }
}
