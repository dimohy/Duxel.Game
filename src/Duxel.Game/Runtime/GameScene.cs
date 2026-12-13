using System.Numerics;
using System.Collections.ObjectModel;

namespace Duxel.Game;

/// <summary>Local 2D pose. Rotation is in radians, clockwise in screen coordinates.</summary>
public readonly record struct Transform2D(Vector2 Position, float Rotation, Vector2 Scale)
{
    public Transform2D(Vector2 position) : this(position, 0, Vector2.One) { }
    public static Transform2D Identity => new(Vector2.Zero);
    public Matrix3x2 Matrix => Matrix3x2.CreateScale(Scale) * Matrix3x2.CreateRotation(Rotation) * Matrix3x2.CreateTranslation(Position);
}

public abstract class GameBehavior
{
    public virtual void Enter(GameObject entity) { }
    public abstract void Update(GameObject entity, GameTick tick, GameInput input);
    public virtual void Exit(GameObject entity) { }
}

public sealed class GameObject
{
    internal GameObject(GameScene scene, string name, Transform2D transform, GameBehavior? behavior, GameObject? parent)
        => (Scene, Name, Transform, Behavior, Parent) = (scene, name, transform, behavior, parent);

    public GameScene Scene { get; }
    public string Name { get; }
    public GameBehavior? Behavior { get; }
    public GameObject? Parent { get; }
    public Transform2D Transform { get; set; }
    public bool Enabled { get; set; } = true;
    public bool Removed { get; internal set; }
    internal bool Started { get; set; }

    public Matrix3x2 WorldMatrix
    {
        get
        {
            var value = Transform.Matrix;
            for (var node = Parent; node != null; node = node.Parent) value *= node.Transform.Matrix;
            return value;
        }
    }
}

/// <summary>Objects always follow their parent in insertion order. A scene owns all behavior lifetimes.</summary>
public sealed class GameScene : IGameSimulation, IDisposable
{
    private readonly List<GameObject> _objects = [];
    private readonly Dictionary<string, GameObject> _byName = new(StringComparer.Ordinal);
    private bool _updating, _disposed, _sweeping, _pendingRemoval;
    public ReadOnlyCollection<GameObject> Objects { get; }
    public string Name { get; }

    public GameScene(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name;
        Objects = _objects.AsReadOnly();
    }

    public GameObject? Find(string name) => _byName.GetValueOrDefault(name) is { Removed: false } obj ? obj : null;

    public GameObject Spawn(string name, Transform2D? transform = null, GameBehavior? behavior = null, GameObject? parent = null)
    {
        CheckMutable();
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (parent != null && (parent.Scene != this || parent.Removed))
            throw new ArgumentException("A parent must belong to this scene and be alive.", nameof(parent));
        var entity = new GameObject(this, name, transform ?? Transform2D.Identity, behavior, parent);
        _byName.Add(name, entity);
        _objects.Add(entity);
        return entity;
    }

    public void Remove(GameObject entity)
    {
        CheckMutable();
        if (entity.Scene != this) throw new ArgumentException("The object belongs to another scene.", nameof(entity));
        if (entity.Removed) return;
        entity.Removed = true;
        foreach (var obj in _objects)
            if (obj.Parent?.Removed == true) obj.Removed = true;
        _pendingRemoval = true;
        if (!_updating) Sweep();
    }

    public bool Update(GameTick tick, GameInput input)
    {
        CheckMutable();
        if (_updating) throw new InvalidOperationException("Recursive scene update.");
        _updating = true;
        try
        {
            // Spawning from a behavior takes effect next tick. Deletion suppresses
            // later callbacks immediately, but keeps indices stable until all updates end.
            int count = _objects.Count;
            for (int i = 0; i < count; i++)
            {
                var obj = _objects[i];
                if (!obj.Enabled || obj.Removed || obj.Behavior == null) continue;
                if (!obj.Started)
                {
                    obj.Behavior.Enter(obj);
                    obj.Started = true;
                }
                if (!obj.Removed && obj.Enabled) obj.Behavior.Update(obj, tick, input);
            }
            return true;
        }
        finally
        {
            _updating = false;
            if (_pendingRemoval) Sweep();
        }
    }

    private void CheckMutable()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_sweeping) throw new InvalidOperationException("Cannot mutate the scene from an exit callback.");
    }

    private void Sweep()
    {
        _sweeping = true;
        List<Exception>? failures = null;
        try
        {
            // Exit children before parents, including on scene transitions. A failed
            // exit must not prevent unrelated objects from releasing their resources.
            for (int i = _objects.Count - 1; i >= 0; --i)
            {
                var obj = _objects[i];
                if (!obj.Removed) continue;
                _byName.Remove(obj.Name);
                if (!obj.Started) continue;
                try { obj.Behavior!.Exit(obj); }
                catch (Exception error) { (failures ??= []).Add(error); }
            }
            _objects.RemoveAll(static o => o.Removed);
            _pendingRemoval = false;
        }
        finally { _sweeping = false; }
        if (failures != null) throw new AggregateException(failures);
    }

    public void Dispose()
    {
        if (_disposed) return;
        if (_updating || _sweeping) throw new InvalidOperationException("Dispose the scene outside callbacks.");
        _disposed = true;
        foreach (var obj in _objects) obj.Removed = true;
        Sweep();
    }
}
