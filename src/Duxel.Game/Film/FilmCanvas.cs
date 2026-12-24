using System.Numerics;
using System.Runtime.InteropServices;
using Duxel.Core;

namespace Duxel.Game;

/// <summary>Draw into a film's color plane in scene coordinates. Vector overlays leave mesh depths untouched.
/// Coordinates are transformed by Transform. Brushes use straight RGBA8.</summary>
public sealed partial class FilmCanvas
{
    private Vector2[] _points = [];
    private float[] _crossings = [];
    private float[] _coverage = [];
    private readonly List<int> _touched = [];
    public UiOffscreenSurface Target { get; private set; }
    public Matrix3x2 Transform { get; set; } = Matrix3x2.Identity;

    public FilmCanvas(UiOffscreenSurface target) => Target = target ?? throw new ArgumentNullException(nameof(target));

    public void Reset(UiOffscreenSurface target)
    {
        Target = target ?? throw new ArgumentNullException(nameof(target));
        Transform = Matrix3x2.Identity;
    }

    /// <summary>Composite a transparent full-frame layer, optionally rendered at twice the resolution
    /// on both axes. Resolve four samples in premultiplied space and keep the nearest covered depth.
    /// Layers are in frame coordinates and do not use Transform.</summary>
    public void DrawLayer(UiOffscreenSurface layer)
    {
        ArgumentNullException.ThrowIfNull(layer);
        var target = Target;
        bool high = layer.Width == 2 * target.Width && layer.Height == 2 * target.Height;
        if (layer == target || !high && (layer.Width != target.Width || layer.Height != target.Height))
            throw new ArgumentException("Use a separate layer at 1x or 2x resolution.", nameof(layer));
        DrawLayer(layer, 0, 0, high);
    }

    /// <summary>Composite a smaller layer at a pixel offset. Negative coordinates clip the layer.
    /// Set doubleSize to resolve a layer rendered with two samples per axis.</summary>
    public void DrawLayer(UiOffscreenSurface layer, int left, int top, bool doubleSize = false)
    {
        ArgumentNullException.ThrowIfNull(layer);
        var target = Target;
        if (layer == target || doubleSize && ((layer.Width | layer.Height) & 1) != 0)
            throw new ArgumentException("Use a separate layer with even dimensions when supersampling.", nameof(layer));
        int scale = doubleSize ? 2 : 1;
        int width = layer.Width / scale, height = layer.Height / scale;
        if (left <= -width || left >= target.Width || top <= -height || top >= target.Height) return;
        int first = Math.Max(0, -top), last = Math.Min(height, target.Height - top);
        int start = Math.Max(0, -left), end = Math.Min(width, target.Width - left);

        void Resolve(int y)
        {
            var colors = target.Colors.Slice((y + top) * target.Width, target.Width);
            var depth = target.Depth.Slice((y + top) * target.Width, target.Width);
            var source = layer.Colors;
            var z = layer.Depth;
            for (int local = start; local < end; ++local)
            {
                int x = local + left;
                int index = y * layer.Width + local;
                if (!doubleSize)
                {
                    if (source[index].Rgba >> 24 == 0) continue;
                    Paint(ref colors[x], source[index], 1);
                    depth[x] = z[index];
                    continue;
                }
                int p = 2 * index, q = p + layer.Width;
                var a = source[p];
                var b = source[p + 1];
                var c = source[q];
                var d = source[q + 1];
                if ((a.Rgba | b.Rgba | c.Rgba | d.Rgba) >> 24 == 0) continue;
                var sum = Premultiply(a) + Premultiply(b) + Premultiply(c) + Premultiply(d);
                var straight = sum / sum.W;
                straight.W = sum.W * .25f;
                Paint(ref colors[x], UiOffscreenSurface.Pack(straight), 1);
                depth[x] = Math.Min(Math.Min(Covered(a, z[p]), Covered(b, z[p + 1])),
                    Math.Min(Covered(c, z[q]), Covered(d, z[q + 1])));
            }
        }

        if ((end - start) * (last - first) < 65536 || OperatingSystem.IsBrowser() || Environment.ProcessorCount == 1)
            for (int y = first; y < last; y++) Resolve(y);
        else Parallel.For(first, last, Resolve);

        static float Covered(UiColor color, float z) => (color.Rgba >> 24) == 0 ? 1 : z;
        static Vector4 Premultiply(UiColor color)
        {
            var sample = UiOffscreenSurface.Unpack(color);
            return sample * new Vector4(sample.W, sample.W, sample.W, 1);
        }
    }

    public void Rectangle(float x, float y, float width, float height, UiColor color) =>
        Fill([new(x, y), new(x + width, y), new(x + width, y + height), new(x, y + height)], color);

    public void Fill(ReadOnlySpan<Vector2> contour, UiColor color) =>
        Fill(contour, default, default, color, color);

    /// <summary>Even-odd fill with a clamped linear color ramp, measured before the transform.</summary>
    public void Fill(ReadOnlySpan<Vector2> contour, Vector2 from, Vector2 to, UiColor first, UiColor last) =>
        FillCore(contour, from, to, first, last, null);

    public void Fill(ReadOnlySpan<Vector2> contour, Vector2 from, Vector2 to, FilmGradient gradient)
    {
        ArgumentNullException.ThrowIfNull(gradient);
        FillCore(contour, from, to, default, default, gradient);
    }

    private void FillCore(ReadOnlySpan<Vector2> contour, Vector2 from, Vector2 to, UiColor first, UiColor last,
        FilmGradient? gradient)
    {
        if (contour.Length < 3) return;
        if (_points.Length < contour.Length)
        {
            int capacity = Math.Max(contour.Length, _points.Length * 2);
            _points = new Vector2[capacity];
            _crossings = new float[capacity];
        }
        float top = Target.Height, bottom = 0;
        for (int i = 0; i < contour.Length; ++i)
        {
            var p = _points[i] = Vector2.Transform(contour[i], Transform);
            top = Math.Min(p.Y, top);
            bottom = Math.Max(p.Y, bottom);
        }
        if (!(top < bottom)) return;
        float dx = 0, dy = 0, origin = 0;
        if (gradient != null || first != last)
        {
            if (!Matrix3x2.Invert(Transform, out var inverse) || from == to)
                throw new ArgumentException("Expected a nondegenerate gradient.");
            var axis = (to - from) / Vector2.DistanceSquared(from, to);
            dx = inverse.M11 * axis.X + inverse.M12 * axis.Y;
            dy = inverse.M21 * axis.X + inverse.M22 * axis.Y;
            origin = Vector2.Dot(inverse.Translation - from, axis);
        }
        var pixels = Target.Colors;
        int end = (int)MathF.Ceiling(Math.Min(Target.Height, bottom));
        for (int y = (int)Math.Max(0, top); y < end; y++)
        {
            float y0 = Math.Max(y, top), y1 = Math.Min(y + 1, bottom);
            float scan = (y0 + y1) * .5f;
            int count = 0;
            var prev = _points[contour.Length - 1];
            for (int i = 0; i < contour.Length; ++i)
            {
                var p = _points[i];
                if ((prev.Y > scan) != (p.Y > scan))
                    _crossings[count++] = prev.X + (scan - prev.Y) / (p.Y - prev.Y) * (p.X - prev.X);
                prev = p;
            }
            if (count > 2) _crossings.AsSpan(0, count).Sort();
            else if (count == 2 && _crossings[0] > _crossings[1])
                (_crossings[0], _crossings[1]) = (_crossings[1], _crossings[0]);
            var line = pixels.Slice(y * Target.Width, Target.Width);
            float value = origin + dy * (y + .5f);
            var solid = dx == 0 ? Sample(value) : default;
            for (int j = 0; j + 1 < count; j += 2)
            {
                float left = Math.Max(0, _crossings[j]), right = Math.Min(_crossings[j + 1], line.Length);
                if (!(left < right)) continue;
                int lo = (int)left, hi = (int)MathF.Ceiling(right);
                if (dx == 0 && hi - lo >= 3)
                {
                    Paint(ref line[lo], solid, (1 - (left - lo)) * (y1 - y0));
                    Paint(line.Slice(lo + 1, hi - lo - 2), solid, y1 - y0);
                    Paint(ref line[hi - 1], solid, (right - (hi - 1)) * (y1 - y0));
                    continue;
                }
                for (int x = lo; x < hi; ++x)
                {
                    var color = dx == 0 ? solid : Sample(value + dx * (x + .5f));
                    Paint(ref line[x], color, (Math.Min(x + 1, right) - Math.Max(x, left)) * (y1 - y0));
                }
            }
        }
        UiColor Sample(float t) => gradient?.Sample(t) ?? Lerp(first, last, t);
    }

    public void Stroke(FilmPath path, float width, UiColor color)
    {
        ArgumentNullException.ThrowIfNull(path);
        var points = path.Points;
        if (points.Length < 2 || width <= 0 || color.Rgba >> 24 == 0) return;
        if (points.Length == 2)
        {
            Line(points[0], points[1], width, color);
            return;
        }
        // A curve is a single mark. Accumulate coverage before blending so the round caps of
        // its chords cannot turn a translucent contour into a string of visible knots.
        var pixels = Target.Colors;
        if (_coverage.Length < pixels.Length) _coverage = new float[pixels.Length];
        for (int i = 1; i < points.Length; i++) Segment(points[i - 1], points[i], width, color, true);
        if (path.Closed) Segment(points[^1], points[0], width, color, true);
        foreach (int index in _touched)
        {
            Paint(ref pixels[index], color, _coverage[index]);
            _coverage[index] = 0;
        }
        _touched.Clear();
    }

    /// <summary>Round caps. Under a nonuniform transform the geometric mean controls stroke width.</summary>
    public void Line(Vector2 from, Vector2 to, float width, UiColor color) => Segment(from, to, width, color, false);

    private void Segment(Vector2 from, Vector2 to, float width, UiColor color, bool accumulate)
    {
        if (width <= 0 || color.Rgba >> 24 == 0) return;
        var a = Vector2.Transform(from, Transform);
        var b = Vector2.Transform(to, Transform);
        float radius = width * .5f * MathF.Sqrt(Math.Abs(Transform.GetDeterminant()));
        var v = b - a;
        float length2 = v.LengthSquared();
        float inv = length2 > 0 ? 1 / length2 : 0;
        var pixels = Target.Colors;
        var lo = Vector2.Max(Vector2.Zero, Vector2.Min(a, b) - new Vector2(radius + .5f));
        var hi = Vector2.Min(new Vector2(Target.Width, Target.Height), Vector2.Max(a, b) + new Vector2(radius + .5f));
        float border = radius + .5f;
        for (int y = (int)lo.Y; y < hi.Y; ++y)
        {
            // Limit long diagonal strokes to the portion crossing the scan line.
            int start = (int)lo.X;
            float end = hi.X;
            if (Math.Abs(v.Y) > 1)
            {
                float mid = a.X + (y + .5f - a.Y) * (v.X / v.Y);
                float spread = border * (1 + Math.Abs(v.X / v.Y)) + 1;
                start = (int)Math.Max(start, mid - spread);
                end = Math.Min(end, mid + spread);
            }
            for (int x = start; x < end; ++x)
            {
                var d = new Vector2(x + .5f, y + .5f) - a;
                float u = Math.Clamp(Vector2.Dot(v, d) * inv, 0, 1);
                float distance = (d - u * v).Length();
                float coverage = Math.Min(1, Math.Min(2 * radius, border - distance));
                if (!(coverage > 0)) continue;
                int index = y * Target.Width + x;
                if (!accumulate) Paint(ref pixels[index], color, coverage);
                else if (_coverage[index] < coverage)
                {
                    if (_coverage[index] == 0) _touched.Add(index);
                    _coverage[index] = coverage;
                }
            }
        }
    }

    /// <summary>Fill an ellipse, or draw an inward ring of the specified width.</summary>
    public void Ellipse(Vector2 center, Vector2 radii, UiColor color, float strokeWidth = 0) =>
        Oval(center, radii, color, color, strokeWidth, false);

    /// <summary>Shade the ellipse from top to bottom in its local coordinates, including a stroked ring.</summary>
    public void GradientEllipse(Vector2 center, Vector2 radii, UiColor top, UiColor bottom, float strokeWidth = 0) =>
        Oval(center, radii, top, bottom, strokeWidth, false);

    /// <summary>A radial light with quadratic falloff to transparent edges.</summary>
    public void Glow(Vector2 center, Vector2 radii, UiColor color) => Oval(center, radii, color, color, 0, true);

    public void RadialGradient(Vector2 center, Vector2 radii, FilmGradient gradient)
    {
        ArgumentNullException.ThrowIfNull(gradient);
        Oval(center, radii, default, default, 0, false, gradient);
    }

    private void Oval(Vector2 center, Vector2 radii, UiColor color, UiColor bottom, float stroke, bool glow,
        FilmGradient? radial = null)
    {
        if (radii.X <= 0 || radii.Y <= 0 || radial == null && (color.Rgba | bottom.Rgba) >> 24 == 0) return;
        var m = Matrix3x2.CreateScale(radii) * Matrix3x2.CreateTranslation(center) * Transform;
        if (!Matrix3x2.Invert(m, out var inverse)) return;
        float sx = new Vector2(m.M11, m.M21).Length(), sy = new Vector2(m.M12, m.M22).Length();
        var extent = new Vector2(sx + 1, sy + 1);
        var min = Vector2.Max(m.Translation - extent, Vector2.Zero);
        var max = Vector2.Min(m.Translation + extent, new Vector2(Target.Width, Target.Height));
        if (max.X <= min.X || max.Y <= min.Y) return;
        // Shrink the two local axes by the stroke width independently. A single normalized
        // threshold makes the ends of a wide ellipse much thicker than the top and bottom.
        bool ring = stroke > 0 && stroke < Math.Min(radii.X, radii.Y);
        var inner = ring ? radii / (radii - new Vector2(stroke)) : default;
        var step = new Vector2(inverse.M11, inverse.M12);
        var down = new Vector2(inverse.M21, inverse.M22);
        var pixels = Target.Colors;
        for (int y = (int)min.Y; y < max.Y; ++y)
        {
            var p = Vector2.Transform(new Vector2(.5f, y + .5f), inverse);
            int offset = y * Target.Width;
            for (int x = (int)min.X; x < max.X; ++x)
            {
                var q = p + step * x;
                float alpha;
                if (glow)
                {
                    float u = 1 - q.Length();
                    alpha = u > 0 ? u * u : 0;
                }
                else
                {
                    alpha = Edge(q, step, down);
                    if (ring && alpha > 0) alpha -= Edge(q * inner, step * inner, down * inner);
                }
                if (alpha > 0)
                    Paint(ref pixels[offset + x], radial?.Sample(q.Length()) ??
                        (color == bottom ? color : Lerp(color, bottom, (q.Y + 1) * .5f)), alpha);
            }
        }

        static float Edge(Vector2 q, Vector2 dx, Vector2 dy)
        {
            // Approximate distance along the screen-space normal for a one-pixel transition.
            float r = q.Length();
            float grad = new Vector2(Vector2.Dot(q, dx), Vector2.Dot(q, dy)).Length();
            float radius = grad > 0 ? r / grad : 1 / Math.Max(dx.Length(), dy.Length());
            return Math.Clamp((1 - r) * radius + .5f, 0, Math.Min(1, 2 * radius));
        }
    }

    internal static UiColor Lerp(UiColor a, UiColor b, float u)
    {
        if (a == b || u <= 0) return a;
        if (u >= 1) return b;
        return UiOffscreenSurface.Pack(Vector4.Lerp(UiOffscreenSurface.Unpack(a), UiOffscreenSurface.Unpack(b), u));
    }

    /// <summary>Paint each of these pixels with the same color.</summary>
    internal static void Paint(Span<UiColor> pixels, UiColor color, float coverage)
    {
        int a = (int)((color.Rgba >> 24) * coverage + .5f);
        if (a <= 0) return;
        if (a >= 255)
        {
            pixels.Fill(color);
            return;
        }
        // The integer blend of an opaque pixel below, for two channels per 32-bit lane.
        ushort w = (ushort)(a + (a >> 7)), v = (ushort)(256 - w);
        var channels = new Vector<uint>(0xff00ff);
        var opaque = new Vector<uint>(0xff000000);
        var own = new Vector<uint>(color.Rgba) | opaque;
        var rb = Vector.AsVectorUInt16(own & channels) * w + new Vector<ushort>(128);
        var ga = Vector.AsVectorUInt16((own >>> 8) & channels) * w + new Vector<ushort>(128);
        var row = MemoryMarshal.Cast<UiColor, uint>(pixels);
        for (; row.Length >= Vector<uint>.Count; row = row[Vector<uint>.Count..], pixels = pixels[Vector<uint>.Count..])
        {
            var below = new Vector<uint>(row);
            if (Vector.LessThanAny(below, opaque))
            {
                foreach (ref var pixel in pixels[..Vector<uint>.Count]) Paint(ref pixel, color, coverage);
                continue;
            }
            var mixed = Vector.AsVectorUInt32((Vector.AsVectorUInt16(below & channels) * v + rb) >>> 8) |
                Vector.AsVectorUInt32((Vector.AsVectorUInt16((below >>> 8) & channels) * v + ga) >>> 8) << 8;
            mixed.CopyTo(row);
        }
        foreach (ref var pixel in pixels) Paint(ref pixel, color, coverage);
    }

    internal static void Paint(ref UiColor pixel, UiColor color, float coverage)
    {
        var f = color.Rgba;
        int a = (int)((f >> 24) * coverage + .5f);
        if (a <= 0) return;
        if (a >= 255) { pixel = color; return; }
        uint b = pixel.Rgba;
        if ((b >> 24) != 255)
        {
            float alpha = a / 255f;
            float behind = (1 - alpha) * (b >> 24) / 255;
            var mixed = (UiOffscreenSurface.Unpack(color) * alpha + UiOffscreenSurface.Unpack(pixel) * behind) / (alpha + behind);
            mixed.W = alpha + behind;
            pixel = UiOffscreenSurface.Pack(mixed);
            return;
        }
        // The common opaque background path blends red and blue in parallel.
        uint w = (uint)(a + (a >> 7)), v = 256 - w;
        uint rb = (((f & 0xff00ff) * w + (b & 0xff00ff) * v + 0x800080) >> 8) & 0xff00ff;
        uint g = (((f & 0xff00) * w + (b & 0xff00) * v + 0x8000) >> 8) & 0xff00;
        pixel = new UiColor(0xff000000 | rb | g);
    }
}
