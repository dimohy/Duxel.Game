using System.Numerics;
using Duxel.Core;

namespace Duxel.Game;

/// <summary>Rectangular UV region. Reverse either endpoint pair to flip an image.</summary>
public readonly record struct SpriteRegion(UiTextureId Texture, UiVector2 Min, UiVector2 Max)
{
    public SpriteRegion(UiTextureId texture) : this(texture, new(0, 0), new(1, 1)) { }

    public SpriteRegion Cell(int columns, int rows, int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(columns);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(rows);
        if (index < 0 || index >= (long)columns * rows) throw new ArgumentOutOfRangeException(nameof(index));
        float dx = (Max.X - Min.X) / columns, dy = (Max.Y - Min.Y) / rows;
        var start = new UiVector2(Min.X + index % columns * dx, Min.Y + index / columns * dy);
        return new(Texture, start, new(start.X + dx, start.Y + dy));
    }
}

public enum AnimationMode { Loop, Once, PingPong }

/// <summary>Sample the same clip from any viewport using simulation time.</summary>
public sealed class SpriteAnimation
{
    private readonly SpriteRegion[] _frames;
    public int Count => _frames.Length;
    public double FramesPerSecond { get; }
    public AnimationMode Mode { get; }
    public SpriteAnimation(ReadOnlySpan<SpriteRegion> frames, double framesPerSecond, AnimationMode mode = AnimationMode.Loop)
    {
        if (frames.IsEmpty) throw new ArgumentException("Supply at least one frame.", nameof(frames));
        if (!double.IsFinite(framesPerSecond) || framesPerSecond <= 0)
            throw new ArgumentOutOfRangeException(nameof(framesPerSecond));
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        _frames = frames.ToArray();
        FramesPerSecond = framesPerSecond;
        Mode = mode;
    }

    public int FrameIndex(double seconds)
    {
        double frame = Math.Floor(seconds * FramesPerSecond);
        if (!double.IsFinite(frame) || seconds < 0) throw new ArgumentOutOfRangeException(nameof(seconds));
        if (Count == 1) return 0;
        if (Mode == AnimationMode.Once) return (int)Math.Min(Count - 1, frame);
        if (Mode == AnimationMode.Loop) return (int)(frame % Count);
        var length = 2L * Count - 2;
        var step = (long)(frame % length);
        return (int)Math.Min(step, length - step);
    }
    public SpriteRegion Sample(double seconds) => _frames[FrameIndex(seconds)];
}

/// <summary>
/// Reusable, ordered batch. Begin and End on the same draw list. Flush before mixing in custom geometry.
/// </summary>
public sealed class SpriteBatch
{
    private readonly UiSpriteQuad[] _buffer;
    private UiDrawListBuilder? _draw;
    private UiTextureId _texture;
    private int _pending;
    public UiCamera2D Camera { get; private set; }
    public UiRect VisibleWorld { get; private set; }
    public int Submitted { get; private set; }
    public int Batches { get; private set; }
    public int Culled { get; private set; }

    public SpriteBatch(int capacity = 1024)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        _buffer = new UiSpriteQuad[capacity];
    }

    public void Begin(UiDrawListBuilder draw, UiCamera2D camera)
    {
        ArgumentNullException.ThrowIfNull(draw);
        if (_draw != null) throw new InvalidOperationException("End the previous batch first.");
        _draw = draw;
        Camera = camera;
        VisibleWorld = camera.GetVisibleWorld(draw.GetClipRect());
        Submitted = Batches = Culled = 0;
        draw.PushClipRect(camera.Viewport);
    }

    /// <summary>Draw an unrotated world-space rectangle. Painter order is preserved across texture changes.</summary>
    public void Rect(SpriteRegion source, UiRect bounds, UiColor color)
    {
        if (_draw == null) throw new InvalidOperationException("Begin a batch before drawing.");
        if (bounds.Width <= 0 || bounds.Height <= 0 || !Visible(bounds)) { ++Culled; return; }
        var min = Camera.WorldToScreen(new(bounds.X, bounds.Y));
        var max = new UiVector2(min.X + bounds.Width * Camera.Zoom, min.Y + bounds.Height * Camera.Zoom);
        Queue(source, min, new(max.X, min.Y), max, new(min.X, max.Y), color);
    }

    /// <summary>Pivot is a fraction of the sprite size. Rotation and non-uniform scale are supported.</summary>
    public void Draw(SpriteRegion source, Vector2 size, Transform2D transform, UiColor color, Vector2? pivot = null)
        => Draw(source, size, transform.Matrix, color, pivot);

    public void Draw(SpriteRegion source, Vector2 size, Matrix3x2 world, UiColor color, Vector2? pivot = null)
    {
        if (_draw == null) throw new InvalidOperationException("Begin a batch before drawing.");
        if (!float.IsFinite(size.X) || !float.IsFinite(size.Y) || size.X <= 0 || size.Y <= 0)
            throw new ArgumentOutOfRangeException(nameof(size));
        var start = -(pivot ?? new Vector2(.5f)) * size;
        var a = Vector2.Transform(start, world);
        var b = a + new Vector2(world.M11, world.M12) * size.X;
        var d = a + new Vector2(world.M21, world.M22) * size.Y;
        var c = b + d - a;
        if (world.M12 == 0 && world.M21 == 0 && world.M11 > 0 && world.M22 > 0)
        {
            Rect(source, new(a.X, a.Y, c.X - a.X, c.Y - a.Y), color);
            return;
        }
        var min = Vector2.Min(Vector2.Min(a, b), Vector2.Min(c, d));
        var max = Vector2.Max(Vector2.Max(a, b), Vector2.Max(c, d));
        if (!Visible(new(min.X, min.Y, max.X - min.X, max.Y - min.Y))) { ++Culled; return; }
        UiVector2 Screen(Vector2 v) => Camera.WorldToScreen(new(v.X, v.Y));
        Queue(source, Screen(a), Screen(b), Screen(c), Screen(d), color);
    }

    private void Queue(SpriteRegion source, UiVector2 a, UiVector2 b, UiVector2 c, UiVector2 d, UiColor color)
    {
        // Never sort transparent sprites. Rotated quads share the same ordered stream.
        if (_pending != 0 && (_texture != source.Texture || _pending == _buffer.Length)) Flush();
        _texture = source.Texture;
        _buffer[_pending++] = new(a, b, c, d, source.Min, source.Max, color);
        ++Submitted;
    }

    private bool Visible(UiRect r)
    {
        var clip = VisibleWorld;
        return clip.Width > 0 && clip.Height > 0 && r.X < clip.X + clip.Width && r.Y < clip.Y + clip.Height
            && r.X + r.Width > clip.X && r.Y + r.Height > clip.Y;
    }

    public void Flush()
    {
        if (_pending == 0) return;
        _draw!.AddSpriteQuadInstances(_texture, _buffer.AsSpan(0, _pending));
        ++Batches;
        _pending = 0;
    }

    public void End()
    {
        if (_draw == null) throw new InvalidOperationException("Begin a batch before ending it.");
        try { Flush(); }
        finally
        {
            _draw.PopClipRect();
            _draw = null;
            _pending = 0;
        }
    }
}
