using System.Numerics;
using Duxel.Game;
using Duxel.Game.Content;
using Duxel.Core;

namespace Duxel.GameStudio;

/// <summary>All templates consume the same document in the editor and standalone player.</summary>
public abstract class StudioGame : IGameSimulation, IDisposable
{
    protected StudioGame(SceneDocument document)
    {
        Document = document.Validate();
        Transforms = new Matrix3x2[document.Entities.Length];
        SpatialTransforms = document.Template == "Windpost" ? new Matrix4x4[Transforms.Length] : [];
        var indices = new Dictionary<string, int>(StringComparer.Ordinal);
        Parents = new int[Transforms.Length];
        for (int i = 0; i < Parents.Length; i++)
        {
            var node = document.Entities[i];
            Parents[i] = node.Parent is { } parent ? indices[parent] : -1;
            indices.Add(node.Name, i);
        }
        Scrub(0);
    }

    public SceneDocument Document { get; private set; }
    public SceneEffects Effects => Document.Effects;

    // Editing the light or a particle parameter must not rewind the game or reload assets.
    internal bool TryApplyEffects(SceneDocument updated)
    {
        if (ReferenceEquals(Document, updated)) return true;
        if (Document with { Effects = updated.Effects } != updated) return false;
        Document = updated;
        return true;
    }

    protected void DrawAtmosphere(StudioCanvas canvas)
    {
        if (Effects.Night == 0 && Effects.EdgeShade == 0) return;
        var area = Camera.Viewport;
        if (Effects.Night > 0)
            canvas.Draw.AddRectFilled(area, new UiColor(17, 23, 81, (byte)(Effects.Night * 170)), canvas.Ui.WhiteTextureId);
        if (Effects.EdgeShade > 0)
        {
            float radius = MathF.Sqrt(area.Width * area.Width + area.Height * area.Height) * .5f;
            var gradient = new UiRadialGradient(new(area.X + area.Width / 2, area.Y + area.Height / 2), radius,
                new(6, 10, 30, 0), new(6, 10, 30, (byte)(Effects.EdgeShade * 30)), new(6, 10, 30, (byte)(Effects.EdgeShade * 227)), .56f);
            canvas.Draw.AddRectFilledRadialGradient(area, gradient, canvas.Ui.WhiteTextureId, area);
        }
    }
    public Matrix3x2[] Transforms { get; }
    public Matrix4x4[] SpatialTransforms { get; }
    public int[] Parents { get; }
    public double Seconds { get; protected set; }
    public bool Won { get; protected set; }
    public bool Lost { get; protected set; }
    public virtual string Objective => Document.Name;
    public abstract string Controls { get; }
    public virtual Vector2 Center => new(480, 320);
    public virtual Vector2 ViewSize => new(960, 640);
    public virtual float PlayZoom => 1;
    public virtual Vector2 CameraFocus => Center;
    public virtual int VisibleCount { get; protected set; }
    public Action<string, float>? Sound { get; set; }
    public UiCamera2D Camera { get; private set; }

    public static StudioGame Create(SceneDocument doc) => doc.Template switch
    {
        "Grove" or "Canvas" => new GroveGame(doc),
        "Marble" => new MarbleGame(doc),
        "City" => new CityGame(doc),
        "Windpost" => new WindpostGame(doc),
        _ => throw new InvalidDataException($"Unknown scene template '{doc.Template}'.")
    };

    public void Scrub(float time)
    {
        Seconds = time;
        for (int i = 0; i < Transforms.Length; i++)
        {
            var pose = Document.Entities[i].Sample(time);
            if (SpatialTransforms.Length > 0)
            {
                Compose(i, pose.Matrix);
                continue;
            }
            var local = pose.Plane.Matrix;
            Transforms[i] = Parents[i] >= 0 ? local * Transforms[Parents[i]] : local;
        }
    }

    protected void Compose(int index, Matrix4x4 local)
    {
        var parent = Parents[index];
        var world = SpatialTransforms[index] = parent < 0 ? local : local * SpatialTransforms[parent];
        Transforms[index] = Matrix3x2.CreateTranslation(world.M41, world.M43);
    }

    public void SetCamera(UiCamera2D camera) => Camera = camera;
    protected Vector2 WorldPointer(GameInput input)
    {
        var point = Camera.ScreenToWorld(new(input.Pointer.X + Camera.Viewport.X, input.Pointer.Y + Camera.Viewport.Y));
        return new(point.X, point.Y);
    }
    public virtual void ValidatePlay() { }
    public virtual int Pick(UiVector2 screen)
    {
        var p = Camera.ScreenToWorld(screen);
        for (int i = Transforms.Length - 1; i >= 0; i--)
        {
            var node = Document.Entities[i];
            if (!node.Visible || !Matrix3x2.Invert(Transforms[i], out var inverse)) continue;
            var local = Vector2.Abs(Vector2.Transform(new(p.X, p.Y), inverse));
            if (local.X <= node.Size.X * .5f && local.Y <= node.Size.Y * .5f) return i;
        }
        return -1;
    }

    public abstract bool Update(GameTick time, GameInput input);
    public abstract void Draw(StudioCanvas graphics, bool playing);
    public virtual void Dispose() { }
}
