using System.Collections.Immutable;
using System.Numerics;
using Duxel.Core;

namespace Duxel.Game.Content;

public readonly record struct Pose(Vector3 Position, Vector3 Rotation, Vector3 Scale)
{
    public Pose(Vector3 position) : this(position, Vector3.Zero, Vector3.One) { }
    public Transform2D Plane => new(new(Position.X, Position.Y), Rotation.Z * (MathF.PI / 180), new(Scale.X, Scale.Y));
    public Matrix4x4 Matrix => Matrix4x4.CreateScale(Scale)
        * Matrix4x4.CreateFromYawPitchRoll(Rotation.Y * MathF.PI / 180, Rotation.X * MathF.PI / 180, Rotation.Z * MathF.PI / 180)
        * Matrix4x4.CreateTranslation(Position);
    public static Pose Lerp(Pose a, Pose b, float t) => new(Vector3.Lerp(a.Position, b.Position, t),
        Vector3.Lerp(a.Rotation, b.Rotation, t), Vector3.Lerp(a.Scale, b.Scale, t));
}

public readonly record struct PoseKey(float Time, Pose Pose);

/// <summary>Serializable scene data. Kind selects a host renderer, Behavior selects trusted C# logic.</summary>
public sealed record SceneNode(string Name, string Kind, Pose Transform)
{
    public string? Parent { get; init; }
    public string? Behavior { get; init; }
    public string? Texture { get; init; }
    public string? Model { get; init; }
    public string? Sound { get; init; }
    public UiColor Tint { get; init; } = new(255, 255, 255);
    public Vector2 Size { get; init; } = new(32);
    public Vector2? Collider { get; init; }
    public bool Visible { get; init; } = true;
    public ImmutableArray<PoseKey> Keys { get; init; } = [];

    public Pose Sample(float seconds)
    {
        if (Keys.IsDefaultOrEmpty) return Transform;
        if (seconds <= Keys[0].Time) return Keys[0].Pose;
        if (seconds >= Keys[^1].Time) return Keys[^1].Pose;
        int lo = 0, hi = Keys.Length - 1;
        while (hi - lo > 1)
        {
            int mid = lo + (hi - lo) / 2;
            if (Keys[mid].Time <= seconds) lo = mid;
            else hi = mid;
        }
        return Pose.Lerp(Keys[lo].Pose, Keys[hi].Pose, (seconds - Keys[lo].Time) / (Keys[hi].Time - Keys[lo].Time));
    }

    public SceneNode SetKey(float time, Pose pose)
    {
        int index = 0;
        while (index < Keys.Length && Keys[index].Time < time) index++;
        var key = new PoseKey(time, pose);
        return this with { Keys = index < Keys.Length && Keys[index].Time == time
            ? Keys.SetItem(index, key) : Keys.Insert(index, key) };
    }
}

/// <summary>Parents precede children. Immutable snapshots are safe to share with undo history and play previews.</summary>
public sealed record SceneDocument(string Name, ImmutableArray<SceneNode> Entities)
{
    internal const int LabelLimit = 256;
    public string Template { get; init; } = "Canvas";
    public float Duration { get; init; } = 4;
    public SceneEffects Effects { get; init; } = SceneEffects.Default;
    public SceneDocument Validate()
    {
        static bool Label(string? s) => !string.IsNullOrWhiteSpace(s) && s.Length <= LabelLimit && !s.Any(char.IsControl);
        static bool Valid(Vector3 v) => float.IsFinite(v.LengthSquared());
        static bool Positive(Vector2 v) => v.X > 0 && v.Y > 0 && float.IsFinite(v.LengthSquared());
        static bool ValidPose(Pose p) => Valid(p.Position) && Valid(p.Rotation) && Valid(p.Scale)
            && p.Scale.X > 0 && p.Scale.Y > 0 && p.Scale.Z > 0;
        if (!Label(Name) || !Label(Template) || !float.IsFinite(Duration) || Duration <= 0 || Entities.IsDefault)
            throw new InvalidDataException("Invalid scene header or duration.");
        if (Effects is null) throw new InvalidDataException("Missing render settings.");
        Effects.Validate();
        var boundsByName = new Dictionary<string, (double Radius, double Min, double Max)>(Entities.Length, StringComparer.Ordinal);
        foreach (var node in Entities)
        {
            (double Radius, double Min, double Max) parent = (0, 1, 1);
            if (node.Parent != null && !boundsByName.TryGetValue(node.Parent, out parent))
                throw new InvalidDataException($"Parent '{node.Parent}' must appear before '{node.Name}'.");
            if (!Label(node.Name) || !Label(node.Kind) || boundsByName.ContainsKey(node.Name))
                throw new InvalidDataException($"Invalid or duplicate entity '{node.Name}'.");
            if (node.Behavior != null && !Label(node.Behavior))
                throw new InvalidDataException($"Invalid behavior on '{node.Name}'.");
            foreach (var path in new[] { node.Texture, node.Model, node.Sound })
                if (path != null && (!Label(path) || Path.IsPathRooted(path) || path.Contains(':') ||
                    path.Split('/', '\\').Any(s => s is ".." or "." or "")))
                    throw new InvalidDataException("Asset paths must be relative to the scene folder.");
            if (!ValidPose(node.Transform) || !Positive(node.Size) ||
                (node.Collider is { } bounds && !Positive(bounds)))
                throw new InvalidDataException($"Invalid transform or size for '{node.Name}'.");
            float last = -1;
            if (node.Keys.IsDefault) throw new InvalidDataException("Keyframes must be initialized.");
            // Endpoints also bound the linearly interpolated poses. Check the entire
            // ancestry before a matrix determinant or squared picking distance overflows.
            double radius = 0, min = double.PositiveInfinity, max = 0;
            void Include(Pose pose)
            {
                radius = Math.Max(radius, pose.Position.Length());
                var s = pose.Scale;
                min = Math.Min(min, Math.Min(Math.Min(s.X, s.Y), s.Z));
                max = Math.Max(max, Math.Max(Math.Max(s.X, s.Y), s.Z));
            }
            Include(node.Transform);
            foreach (var key in node.Keys)
            {
                if (!float.IsFinite(key.Time) || key.Time < 0 || key.Time > Duration || key.Time <= last || !ValidPose(key.Pose))
                    throw new InvalidDataException($"Invalid or unordered keyframe on '{node.Name}'.");
                last = key.Time;
                Include(key.Pose);
            }
            double world = parent.Radius + parent.Max * radius;
            min *= parent.Min;
            max *= parent.Max;
            double outer = world + Math.Max(node.Size.Length(), node.Collider?.Length() ?? 0) * max;
            if (!float.IsNormal((float)(min * min * min)) || !float.IsFinite((float)(max * max * max)) ||
                !float.IsFinite((float)(outer * outer)))
                throw new InvalidDataException($"Transform hierarchy for '{node.Name}' exceeds numeric range.");
            boundsByName.Add(node.Name, (world, min, max));
        }
        return this;
    }

    public GameScene Instantiate(IReadOnlyDictionary<string, Func<SceneNode, GameBehavior>> behaviors)
    {
        Validate();
        // Resolve names before constructing objects. YAML cannot name arbitrary CLR types
        // or run code from disk. Only factories supplied by the embedding app are used.
        foreach (var node in Entities)
            if (node.Behavior != null && !behaviors.ContainsKey(node.Behavior))
                throw new InvalidDataException($"Unregistered behavior '{node.Behavior}'.");
        var scene = new GameScene(Name);
        foreach (var node in Entities)
        {
            var logic = node.Behavior != null ? behaviors[node.Behavior](node) : null;
            scene.Spawn(node.Name, node.Transform.Plane, logic, node.Parent != null ? scene.Find(node.Parent) : null);
        }
        return scene;
    }
}
