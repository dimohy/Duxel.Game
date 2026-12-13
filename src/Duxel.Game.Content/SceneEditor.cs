using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;

namespace Duxel.Game.Content;

/// <summary>Undoable document. Editing is independent of simulation so stopping play restores the authoring state.</summary>
public sealed class SceneEditor
{
    private readonly record struct Snapshot(SceneDocument Document, int Selection);
    private readonly List<Snapshot> _history = [];
    private readonly int _limit;
    private int _cursor;
    private Snapshot? _gesture;
    private SceneDocument _saved;
    private byte[]? _diskHash;
    public SceneDocument Document { get; private set; }
    public int Selection { get; private set; }
    public SceneNode? Selected => Selection >= 0 ? Document.Entities[Selection] : null;
    public string? FilePath { get; private set; }
    public bool Modified => !ReferenceEquals(Document, _saved);
    public bool CanUndo => _cursor > 0;
    public bool CanRedo => _cursor < _history.Count - 1;
    public bool InGesture => _gesture.HasValue;

    public SceneEditor(SceneDocument scene, int undoLimit = 128)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(undoLimit);
        _limit = undoLimit;
        _saved = Document = scene.Validate();
        Selection = scene.Entities.IsEmpty ? -1 : 0;
        _history.Add(new(Document, Selection));
    }

    public void Select(int index)
    {
        if (index < -1 || index >= Document.Entities.Length) throw new ArgumentOutOfRangeException(nameof(index));
        EndGesture();
        Selection = index;
        _history[_cursor] = new(Document, Selection);
    }

    public void Add(SceneNode node) =>
        Commit(Document with { Entities = Document.Entities.Add(node) }, Document.Entities.Length);

    public void SetDuration(float seconds) => Commit(Document with { Duration = seconds }, Selection);
    public void SetEffects(SceneEffects effects)
    {
        ArgumentNullException.ThrowIfNull(effects);
        if (Document.Effects == effects) return;
        // Effects are independent of entities. A slider gesture need not revalidate every transform.
        CommitValidated(Document with { Effects = effects.Validate() }, Selection);
    }
    public void Rename(string name) => Commit(Document with { Name = name }, Selection);

    public void Duplicate() => Duplicate(new(24, 24, 0));

    public void Duplicate(System.Numerics.Vector3 offset)
    {
        if (Selected is not { } node) return;
        Add(node with
        {
            Name = UniqueName(node.Name),
            Transform = node.Transform with { Position = node.Transform.Position + offset },
            Keys = node.Keys.Select(key => key with { Pose = key.Pose with { Position = key.Pose.Position + offset } }).ToImmutableArray()
        });
    }

    public string UniqueName(string stem)
    {
        var names = Document.Entities.Select(n => n.Name).ToHashSet(StringComparer.Ordinal);
        if (!names.Contains(stem)) return stem;
        for (int id = 2; ; ++id)
        {
            string suffix = $" {id}";
            int end = Math.Min(stem.Length, SceneDocument.LabelLimit - suffix.Length);
            if (end > 0 && char.IsHighSurrogate(stem[end - 1])) end--;
            var candidate = stem[..end] + suffix;
            if (!names.Contains(candidate)) return candidate;
        }
    }

    public void Delete()
    {
        if (Selected is not { } node) return;
        var removing = new HashSet<string>(StringComparer.Ordinal) { node.Name };
        var kept = ImmutableArray.CreateBuilder<SceneNode>();
        foreach (var item in Document.Entities)
        {
            if (item.Parent != null && removing.Contains(item.Parent)) removing.Add(item.Name);
            if (!removing.Contains(item.Name)) kept.Add(item);
        }
        Commit(Document with { Entities = kept.ToImmutable() }, Math.Min(Selection, kept.Count - 1));
    }

    public void Replace(SceneNode replacement)
    {
        var old = Selected ?? throw new InvalidOperationException("Select an object first.");
        if (old == replacement) return;
        if (old.Name == replacement.Name)
        {
            Commit(Document with { Entities = Document.Entities.SetItem(Selection, replacement) }, Selection);
            return;
        }
        var nodes = Document.Entities.ToBuilder();
        nodes[Selection] = replacement;
        for (int i = Selection + 1; i < nodes.Count; ++i)
            if (nodes[i].Parent == old.Name)
                nodes[i] = nodes[i] with { Parent = replacement.Name };
        Commit(Document with { Entities = nodes.MoveToImmutable() }, Selection);
    }

    /// <summary>Use for a continuous drag. Intermediate transforms are visible but undo as one edit.</summary>
    public void BeginGesture() => _gesture ??= new(Document, Selection);
    public void EndGesture(bool cancel = false)
    {
        if (_gesture is not { } origin) return;
        _gesture = null;
        if (cancel || Document == origin.Document) Restore(origin);
        else if (!ReferenceEquals(Document, origin.Document)) Push();
    }

    private void Commit(SceneDocument doc, int selection)
        => CommitValidated(doc.Validate(), selection);

    private void CommitValidated(SceneDocument doc, int selection)
    {
        Document = doc;
        Selection = selection;
        if (!InGesture) Push();
    }

    private void Push()
    {
        _history.RemoveRange(_cursor + 1, _history.Count - 1 - _cursor);
        _history.Add(new(Document, Selection));
        if (_history.Count - 1 > _limit) _history.RemoveAt(0);
        _cursor = _history.Count - 1;
    }

    private void Restore(Snapshot snapshot) => (Document, Selection) = (snapshot.Document, snapshot.Selection);
    public void Undo() { EndGesture(); if (CanUndo) Restore(_history[--_cursor]); }
    public void Redo() { EndGesture(); if (CanRedo) Restore(_history[++_cursor]); }

    public static SceneEditor Open(string path)
    {
        var fullPath = Path.GetFullPath(path);
        var bytes = File.ReadAllBytes(fullPath);
        var yaml = new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF');
        return new(SceneYaml.Parse(yaml)) { FilePath = fullPath, _diskHash = SHA256.HashData(bytes) };
    }

    /// <summary>Save in the same directory using atomic replacement. Refuse to overwrite an unrelated or externally edited file.</summary>
    public void Save(string? path = null)
    {
        EndGesture();
        var destination = Path.GetFullPath(path ?? FilePath ?? throw new InvalidOperationException("Supply a file name."));
        var yaml = SceneYaml.Write(Document);
        if (SceneYaml.Write(SceneYaml.Parse(yaml)) != yaml)
            throw new InvalidDataException("The scene does not round-trip through YAML.");
        var bytes = Encoding.UTF8.GetBytes(yaml);
        var folder = Path.GetDirectoryName(destination)!;
        Directory.CreateDirectory(folder);
        var temp = Path.Combine(folder, "." + Guid.NewGuid().ToString("N") + ".tmp");
        bool same = string.Equals(destination, FilePath, OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        try
        {
            File.WriteAllBytes(temp, bytes);
            if (same && (_diskHash == null || !File.Exists(destination) ||
                !_diskHash.AsSpan().SequenceEqual(SHA256.HashData(File.ReadAllBytes(destination)))))
                throw new IOException("Scene changed on disk. Open it again or save to a new file.");
            File.Move(temp, destination, overwrite: same);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        _saved = Document;
        FilePath = destination;
        _diskHash = SHA256.HashData(bytes);
    }
}
