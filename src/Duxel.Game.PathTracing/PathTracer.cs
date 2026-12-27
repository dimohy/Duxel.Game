using System.Numerics;
using System.Runtime.CompilerServices;
using Duxel.Core;

namespace Duxel.Game.PathTracing;

/// <summary>Renders meshes with physically based light: soft shadows, metal, glass, varnish and light that bounces from surface to
/// surface. Every picture starts noisy and gets cleaner with each sample.</summary>
/// <remarks>Set the camera, the lights and the sky. Call <see cref="Begin"/>, <see cref="Add"/> for every mesh and <see cref="End"/>.
/// Then call <see cref="Render(int)"/> and read the picture with <see cref="CopyTo"/>. The graphics adapter does the work when there is
/// one, see <see cref="Gpu.Mode"/>. All colors are linear light.</remarks>
public sealed class PathTracer : IDisposable
{
    /// <summary>One corner of a mesh, before it is placed.</summary>
    private readonly record struct Corner(Vector3 Position, Vector3 Normal, Vector2 UV, Vector3 Color);

    /// <summary>One mesh in the scene. The rows turn its normals.</summary>
    private struct Part
    {
        public Vector3 RowX, RowY, RowZ;
        public int Indices, Corners, Body, Edges, EdgeLength;
        /// <summary>Cells of the edge table per unit of the mesh.</summary>
        public float EdgeScale;

        /// <summary>From the mesh to the scene, for normals and slopes. The length changes.</summary>
        public readonly Vector3 Turn(Vector3 v) => new(Vector3.Dot(RowX, v), Vector3.Dot(RowY, v), Vector3.Dot(RowZ, v));
    }

    /// <summary>A mesh that stays the same and keeps its corners from list to list.</summary>
    private sealed class Mesh(int indices, int corners)
    {
        public readonly int Indices = indices, Corners = corners;
        /// <summary>The tables of the sharp edges by width of the cells.</summary>
        public readonly Dictionary<int, EdgeTable> Edges = [];
        /// <summary>The list that used the mesh last.</summary>
        public int Used;
    }

    /// <summary>See <see cref="PathEdges.Near"/>.</summary>
    private sealed class EdgeTable(int first, int length, float cell)
    {
        public readonly int First = first, Length = length;
        public readonly float Cell = cell;
        public int Used;
    }

    private const float Far = 1e30f;
    private readonly GpuArray<float> _tables = new(PathTables.Values);
    private readonly GpuArray<Vector4> _color, _half;
    private readonly GpuArray<Vector3> _albedo, _normal;
    private readonly GpuArray<int> _done, _pixels;
    /// <summary>All pixels in squares of 8 x 8, so that neighbors work together.</summary>
    private readonly int[] _all;
    private readonly float[] _filter = new float[Steps + 1];
    private const int Steps = 128;

    // Meshes that were added before keep their corners. Those with joints change with every pose and go to the end of the lists.
    private readonly ConditionalWeakTable<UiMeshGeometry, Mesh> _known = [];
    private readonly List<Corner> _corners = [];
    private readonly List<int> _indices = [];
    private readonly List<Corner> _posedCorners = [];
    private readonly List<int> _posedIndices = [], _posedParts = [];
    private readonly List<int> _edges = [];
    private readonly List<Part> _parts = [];
    private readonly List<PathMaterial> _materials = [];
    private GpuArray<Corner> _cornerValues = new(1);
    private GpuArray<int> _indexValues = new(1), _edgeValues = new(1);
    private bool _sent, _edgesSent;
    /// <summary>The number of this list, and how much of the kept lists it uses.</summary>
    private int _list, _usedCorners, _usedIndices, _usedEdges;
    private Part[] _partValues = [];
    private PathMaterial[] _materialValues = [];
    private readonly MeshRayScene _rays = new();
    private bool _building, _rounded;

    /// <param name="width">Of the picture in pixels.</param>
    public PathTracer(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        int pixels = checked(width * height);
        (Width, Height) = (width, height);
        (_color, _half, _albedo, _normal, _done, _pixels) = (new(pixels), new(pixels), new(pixels), new(pixels), new(pixels), new(pixels));
        _all = new int[pixels];
        const int side = 8;
        for (int top = 0, i = 0; top < height; top += side)
            for (int left = 0; left < width; left += side)
                for (int y = top; y < Math.Min(height, top + side); y++)
                    for (int x = left; x < Math.Min(width, left + side); x++) _all[i++] = y * width + x;
        _rays.Begin();
        _rays.End();
        FillFilter();
    }

    public int Width { get; }
    public int Height { get; }

    public PathCamera Camera { get; set; } = PathCamera.Look(new(0, 0, 5), default, MathF.PI / 4);

    public IReadOnlyList<PathLight> Lights { get; set; } = [];

    /// <summary>The light that arrives from everywhere outside the scene, by direction. <see cref="Gradient"/> makes a simple one. The
    /// function runs on the graphics adapter under the rules of <see cref="Gpu"/>.</summary>
    public Func<Vector3, Vector3> Sky { get; set; } = Gradient(default, default);

    /// <summary>Changes the material from place to place, for example with a pattern. It gets the place and the material of the mesh and
    /// returns the material to use. The function runs on the graphics adapter under the rules of <see cref="Gpu"/>.</summary>
    public Func<PathPoint, PathMaterial, PathMaterial>? Surface { get; set; }

    /// <summary>How often light may bounce from surface to surface on its way to the camera. Zero shows only surfaces that lamps and the
    /// sky reach directly. The next three limits count in the same way.</summary>
    public int Bounces { get; set; } = 8;
    /// <summary>How many of the bounces may be on dull surfaces.</summary>
    public int DullBounces { get; set; } = 4;
    /// <summary>How many of the bounces may be reflections.</summary>
    public int MirrorBounces { get; set; } = 4;
    /// <summary>How often light may pass through a surface.</summary>
    public int GlassBounces { get; set; } = 8;

    /// <summary>Light that reaches a dull surface by way of a mirror or through glass. It is slow to become free of noise. Without it
    /// glass throws a full shadow.</summary>
    public bool Caustics { get; set; } = true;

    /// <summary>The brightest that one sample of bounced light may be. It avoids single bright dots. Zero has no limit.</summary>
    public float Limit { get; set; } = 10;

    /// <summary>Makes reflections softer that are only seen by way of dull surfaces. It avoids noise. Zero keeps them exact.</summary>
    public float Soften { get; set; } = 1;

    /// <summary>The whole width of the pixel filter in pixels. Most of its weight lies in the middle third. Smaller is crisper.</summary>
    public float FilterWidth
    {
        get;
        set
        {
            if (!(value is >= 0 and <= 16)) throw new ArgumentOutOfRangeException(nameof(value));
            field = value;
        }
    } = 3;

    /// <summary>Another number gives another pattern of noise. The same number gives the same picture.</summary>
    public int Seed { get; set; }

    /// <summary>The most samples that any pixel has so far.</summary>
    public int Samples { get; private set; }

    /// <summary>Triangles in the scene.</summary>
    public int Triangles => _rays.Triangles;

    /// <summary>A sky that changes from bottom to top. The heights go from -1, straight down, to 1, straight up.</summary>
    public static Func<Vector3, Vector3> Gradient(Vector3 low, Vector3 high, float from = -1, float to = 1)
    {
        if (!(to > from)) throw new ArgumentException("The upper height must be greater than the lower one.");
        float scale = 1 / (to - from);
        return direction => Vector3.Lerp(low, high, Math.Clamp((direction.Y - from) * scale, 0f, 1f));
    }

    /// <summary>Start a new list of meshes. What was added before is gone. The picture so far stays, so that the next samples can show
    /// a later moment and moving objects blur. Call <see cref="Restart"/> for a new picture.</summary>
    public void Begin()
    {
        // An error may have left a list open.
        if (_building) _rays.End();
        _building = true;
        _rays.Begin();
        _parts.Clear();
        _materials.Clear();
        _posedCorners.Clear();
        _posedIndices.Clear();
        _posedParts.Clear();
        _rounded = false;
        _list++;
        // Meshes that are no longer in use make room when they take more than the others.
        const int few = 1 << 16;
        if (_corners.Count > 2 * (long)_usedCorners + few || _indices.Count > 2 * (long)_usedIndices + few || _edges.Count > 2 * (long)_usedEdges + few)
        {
            _known.Clear();
            _corners.Clear();
            _indices.Clear();
            _edges.Clear();
            _sent = _edgesSent = false;
        }
        _usedCorners = _usedIndices = _usedEdges = 0;
    }

    /// <summary>Place a mesh in the scene.</summary>
    /// <param name="body">Meshes with the same number form one object of several materials. An edge where they meet is rounded too, if it
    /// is an edge of the mesh. Without a number a mesh is an object of its own.</param>
    /// <returns>The number of the part, counted from zero.</returns>
    public int Add(UiMeshGeometry mesh, in Matrix4x4 world, in PathMaterial material, int body = -1, ReadOnlySpan<Matrix4x4> joints = default)
    {
        if (!_building) throw new InvalidOperationException("Call Begin before adding meshes.");
        if (!material.IsValid) throw new ArgumentException("The material has values that are not possible.", nameof(material));
        if (!Matrix4x4.Invert(world, out var inverse)) throw new ArgumentException("The mesh is placed flat.", nameof(world));
        _rays.Add(_parts.Count, mesh, world, joints);
        if (mesh.RequiredJoints > 0)
        {
            _posedParts.Add(_parts.Count);
            var (first, corner) = (_posedIndices.Count, _posedCorners.Count);
            Store(mesh, joints, _posedCorners, _posedIndices);
            return Place(first, corner, null, inverse, material, body);
        }
        if (!_known.TryGetValue(mesh, out var stored))
        {
            stored = new(_indices.Count, _corners.Count);
            Store(mesh, default, _corners, _indices);
            _known.Add(mesh, stored);
            _sent = false;
        }
        if (stored.Used != _list)
        {
            stored.Used = _list;
            _usedCorners += mesh.Vertices.Length;
            _usedIndices += mesh.Indices.Length;
        }
        return Place(stored.Indices, stored.Corners, material.Edge > 0 ? FindEdges(mesh, stored, material.Edge, inverse) : null, inverse, material, body);
    }

    /// <summary>Make a table of the places near sharp edges, unless there is one that fits.</summary>
    private EdgeTable FindEdges(UiMeshGeometry mesh, Mesh stored, float radius, in Matrix4x4 inverse)
    {
        // How far the radius reaches along each axis of the mesh.
        float x = new Vector3(inverse.M11, inverse.M21, inverse.M31).LengthSquared(), y = new Vector3(inverse.M12, inverse.M22, inverse.M32).LengthSquared();
        float reach = radius * MathF.Sqrt(MathF.Max(MathF.Max(x, y), new Vector3(inverse.M13, inverse.M23, inverse.M33).LengthSquared()));
        // Only some widths exist, so that an object that grows or shrinks needs few tables. Rotations change the length by rounding.
        const float step = 1.25f;
        int size = (int)Math.Clamp(MathF.Ceiling(MathF.Log(reach * 1.0001f, step)), -300f, 300f);
        if (!stored.Edges.TryGetValue(size, out var edges))
        {
            float cell = MathF.Pow(step, size);
            var table = cell >= reach ? PathEdges.Find(mesh, cell) : null;
            edges = new(_edges.Count, table?.Length ?? -1, cell);
            if (table is { Length: > 0 })
            {
                _edges.AddRange(table);
                _edgesSent = false;
            }
            stored.Edges.Add(size, edges);
        }
        if (edges.Used != _list) _usedEdges += Math.Max(0, edges.Length);
        edges.Used = _list;
        return edges;
    }

    private int Place(int indices, int corners, EdgeTable? edges, in Matrix4x4 inverse, in PathMaterial material, int body)
    {
        int number = _parts.Count;
        _parts.Add(new()
        {
            RowX = new(inverse.M11, inverse.M12, inverse.M13), RowY = new(inverse.M21, inverse.M22, inverse.M23),
            RowZ = new(inverse.M31, inverse.M32, inverse.M33),
            Indices = indices, Corners = corners, Body = body >= 0 ? body : -1 - number,
            Edges = edges?.First ?? 0, EdgeLength = edges?.Length ?? -1, EdgeScale = edges != null ? 1 / edges.Cell : 0
        });
        _materials.Add(material);
        _rounded |= material.Edge > 0;
        return number;
    }

    private static void Store(UiMeshGeometry mesh, ReadOnlySpan<Matrix4x4> joints, List<Corner> corners, List<int> indices)
    {
        foreach (ref readonly var vertex in mesh.Vertices)
        {
            var normal = vertex.Normal;
            if (joints.Length > 0 && vertex.Weights != default && Matrix4x4.Invert(vertex.SkinTransform(joints), out var inverse))
                normal = Vector3.TransformNormal(normal, Matrix4x4.Transpose(inverse));
            uint color = vertex.Color.Rgba;
            corners.Add(new(vertex.Position, normal, vertex.UV, UiSrgb.ToLinear(new Vector3(color & 255, (color >> 8) & 255, (color >> 16) & 255) / 255)));
        }
        foreach (var index in mesh.Indices) indices.Add((int)index);
    }

    /// <summary>Finish the list of meshes.</summary>
    public void End()
    {
        if (!_building) throw new InvalidOperationException("No list of meshes to finish.");
        _building = false;
        _rays.End();
        foreach (int number in _posedParts)
        {
            ref var part = ref System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_parts)[number];
            part.Corners += _corners.Count;
            part.Indices += _indices.Count;
        }
        _partValues = [.. _parts];
        _materialValues = [.. _materials];
        if (!_edgesSent) Send(ref _edgeValues, _edges, []);
        _edgesSent = true;
        if (!_sent || _posedParts.Count > 0)
        {
            _sent = false;
            Send(ref _cornerValues, _corners, _posedCorners);
            Send(ref _indexValues, _indices, _posedIndices);
        }
        // The place behind the kept meshes is only read by parts with joints, and those are sent again.
        _sent = true;

        static void Send<T>(ref GpuArray<T> target, List<T> kept, List<T> posed) where T : unmanaged
        {
            int length = kept.Count + posed.Count;
            if (length == 0) return;
            if (target.Length != length)
            {
                var larger = new GpuArray<T>(length);
                target.Dispose();
                target = larger;
            }
            if (posed.Count == 0) target.CopyFrom(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(kept));
            else
            {
                var values = new T[length];
                kept.CopyTo(values);
                posed.CopyTo(values, kept.Count);
                target.CopyFrom(values);
            }
        }
    }

    /// <summary>Forget the picture and begin again without samples.</summary>
    public void Restart()
    {
        _color.Clear();
        _half.Clear();
        _albedo.Clear();
        _normal.Clear();
        _done.Clear();
        Samples = 0;
    }

    /// <summary>Add this many samples to every pixel. More samples can follow.</summary>
    public void Render(int samples)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(samples);
        if (_building) throw new InvalidOperationException("Call End before rendering.");
        _pixels.CopyFrom(_all);
        Trace(samples, _all.Length);
    }

    /// <summary>Add samples until the picture is clean enough. Pixels that are clean stop early.</summary>
    /// <param name="most">The most samples for a pixel, with those so far.</param>
    /// <param name="noise">How much noise may stay. .01 is nearly clean, .03 suits a picture that a denoiser finishes.</param>
    public void Render(int most, float noise)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(most);
        if (!(noise > 0)) throw new ArgumentOutOfRangeException(nameof(noise));
        if (_building) throw new InvalidOperationException("Call End before rendering.");
        // Too few samples can look alike by chance.
        int least = Math.Clamp((int)(16 / MathF.Pow(noise, .3f)), 16, 256) & ~1, open = _all.Length;
        _done.Clear();
        _pixels.CopyFrom(_all);
        if (Samples >= least) open = Close(noise);
        while (Samples < most && open > 0)
        {
            Trace(Math.Min(most - Samples, Samples < least ? least - Samples : 16), open);
            if (Samples < most) open = Close(noise);
        }
    }

    /// <summary>Find the pixels that need more samples, with their neighbors.</summary>
    private int Close(float noise)
    {
        int width = Width, height = Height;
        var (color, half, done) = (_color, _half, _done);
        // 1 is clean, 2 is clean but maybe next to one that is not, 0 is not clean.
        Gpu.For(width * height, i =>
        {
            if (done[i] == 1) return;
            var all = color[i];
            var part = half[i];
            var mean = new Vector3(all.X, all.Y, all.Z) / MathF.Max(1, all.W);
            var other = new Vector3(part.X, part.Y, part.Z) / MathF.Max(1, part.W);
            float light = mean.X + mean.Y + mean.Z, change = MathF.Abs(mean.X - other.X) + MathF.Abs(mean.Y - other.Y) + MathF.Abs(mean.Z - other.Z);
            done[i] = change < noise * (1e-4f + (light < 1 ? MathF.Sqrt(light) : light)) ? 2 : 0;
        });
        Gpu.For(width, height, (x, y) =>
        {
            int i = y * width + x;
            if (done[i] != 2) return;
            for (int v = Math.Max(0, y - 1); v <= Math.Min(height - 1, y + 1); v++)
                for (int u = Math.Max(0, x - 1); u <= Math.Min(width - 1, x + 1); u++)
                    if (done[v * width + u] == 0) return;
            done[i] = 3;
        });
        Gpu.For(width * height, i => done[i] = done[i] is 1 or 3 ? 1 : 0);
        var values = done.Values;
        var pixels = _pixels.Span;
        int open = 0;
        foreach (int pixel in _all) if (values[pixel] == 0) pixels[open++] = pixel;
        return open;
    }

    /// <summary>The picture as linear light, from the top left. The other two help a denoiser. They hold the plain colors of the surfaces and
    /// their directions. Pass empty spans to skip them.</summary>
    public void CopyTo(Span<Vector3> color, Span<Vector3> albedo = default, Span<Vector3> normal = default)
    {
        int pixels = Width * Height;
        if (color.Length < pixels || albedo.Length > 0 && albedo.Length < pixels || normal.Length > 0 && normal.Length < pixels)
            throw new ArgumentException("The target is too short.");
        if (Samples == 0) throw new InvalidOperationException("Call Render first.");
        var values = _color.Values;
        for (int i = 0; i < pixels; i++) color[i] = new Vector3(values[i].X, values[i].Y, values[i].Z) / values[i].W;
        Copy(_albedo, albedo, values);
        Copy(_normal, normal, values);

        static void Copy(GpuArray<Vector3> source, Span<Vector3> target, ReadOnlySpan<Vector4> counts)
        {
            if (target.Length == 0) return;
            source.CopyTo(target);
            for (int i = 0; i < counts.Length; i++) target[i] /= counts[i].W;
        }
    }

    /// <summary>The average number of samples per pixel.</summary>
    public double AverageSamples
    {
        get
        {
            double sum = 0;
            foreach (var value in _color.Values) sum += value.W;
            return sum / _color.Length;
        }
    }

    public void Dispose()
    {
        _tables.Dispose();
        _color.Dispose();
        _half.Dispose();
        _albedo.Dispose();
        _normal.Dispose();
        _done.Dispose();
        _pixels.Dispose();
        _cornerValues.Dispose();
        _indexValues.Dispose();
        _edgeValues.Dispose();
    }

    /// <summary>Where a share of all samples falls between -.5 and .5, for a Blackman-Harris window.</summary>
    private void FillFilter()
    {
        const int parts = 4096;
        double Window(double x) => .35875 - .48829 * Math.Cos(2 * Math.PI * x) + .14128 * Math.Cos(4 * Math.PI * x) - .01168 * Math.Cos(6 * Math.PI * x);
        double all = 0, sum = 0;
        for (int i = 0; i < parts; i++) all += Window((i + .5) / parts);
        int next = 0;
        for (int i = 0; i < parts; i++)
        {
            double share = Window((i + .5) / parts) / all;
            while (next <= Steps && sum + share >= next / (double)Steps)
                _filter[next] = (float)((i + Math.Clamp((next++ / (double)Steps - sum) / share, 0, 1)) / parts - .5);
            sum += share;
        }
        while (next <= Steps) _filter[next++] = .5f;
    }

    /// <summary>Add samples to the first pixels of the list.</summary>
    private void Trace(int samples, int count)
    {
        var walk = new Walk
        {
            Rays = _rays, Tables = _tables, Corners = _cornerValues, Indices = _indexValues, Edges = _edgeValues, Parts = _partValues, Materials = _materialValues,
            Lamps = [.. Lights.Select(light => light.Place())], Sky = Sky, Surface = Surface, Camera = Camera, Filter = _filter,
            FilterWidth = FilterWidth, Width = Width, Height = Height, Bounces = Math.Clamp(Bounces, 0, 256), DullBounces = DullBounces,
            MirrorBounces = MirrorBounces, GlassBounces = GlassBounces, Caustics = Caustics, Rounded = _rounded,
            Limit = Limit > 0 ? Limit * 3 : float.MaxValue, Soften = Soften > 0 ? 1 / Soften : float.MaxValue
        };
        if (walk.Lamps.Length == 0) walk.Lamps = [default];
        uint seed = PathRandom.Mix((uint)Seed * 0x9E3779B9u + 0x2545F491u);
        int width = Width;
        var (color, half, albedo, normal, pixels) = (_color, _half, _albedo, _normal, _pixels);
        // The driver allows a loop only a short time, and the parts of a loop follow from the time of the last one. So all loops do
        // about the same.
        for (int left = samples; left > 0;)
        {
            int first = Samples, few = Math.Min(left, 8);
            Gpu.For(count, i =>
            {
                int pixel = pixels[i];
                Vector3 all = Vector3.Zero, odd = Vector3.Zero, colors = Vector3.Zero, directions = Vector3.Zero;
                int odds = 0;
                for (int s = first; s < first + few; s++)
                {
                    var random = new PathRandom((uint)s, PathRandom.Mix((uint)pixel ^ seed));
                    var light = walk.Follow(pixel % width, pixel / width, ref random, ref colors, ref directions);
                    all += light;
                    if ((s & 1) == 0) continue;
                    odd += light;
                    odds++;
                }
                color[pixel] += new Vector4(all, few);
                half[pixel] += new Vector4(odd, odds);
                albedo[pixel] += colors;
                normal[pixel] += directions;
            });
            Samples += few;
            left -= few;
        }
    }

    /// <summary>Everything that a path needs.</summary>
    private sealed class Walk
    {
        public required MeshRayScene Rays;
        public required GpuArray<float> Tables;
        public required GpuArray<Corner> Corners;
        public required GpuArray<int> Indices, Edges;
        public required Part[] Parts;
        public required PathMaterial[] Materials;
        public required PathLamp[] Lamps;
        public required Func<Vector3, Vector3> Sky;
        public required Func<PathPoint, PathMaterial, PathMaterial>? Surface;
        public required PathCamera Camera;
        public required float[] Filter;
        public required float FilterWidth, Limit, Soften;
        public required int Width, Height, Bounces, DullBounces, MirrorBounces, GlassBounces;
        public required bool Caustics, Rounded;

        /// <summary>Follow light backwards from one pixel.</summary>
        public Vector3 Follow(int x, int y, ref PathRandom random, ref Vector3 colors, ref Vector3 directions)
        {
            var film = random.Pair();
            var lens = random.Pair();
            float across = (2 * (x + .5f + Shift(film.X)) - Width) / Height * Camera.Slope, along = (1 - 2 * (y + .5f + Shift(film.Y)) / Height) * Camera.Slope;
            var forward = Camera.Forward + Camera.Right * across + Camera.Up * along;
            var origin = Camera.Eye;
            if (Camera.Aperture > 0)
            {
                float r = Camera.Aperture * MathF.Sqrt(lens.X), turn = 2 * MathF.PI * lens.Y;
                var focus = forward * Camera.Focus;
                var offset = Camera.Right * (r * MathF.Cos(turn)) + Camera.Up * (r * MathF.Sin(turn));
                origin += offset;
                forward = focus - offset;
            }
            var direction = Vector3.Normalize(forward);

            Vector3 light = Vector3.Zero, weight = Vector3.One, seen = Vector3.One, from = Vector3.Zero, fromFace = Vector3.Zero;
            // The density of the last direction, zero for the camera. The least density so far tells how blurry the path is.
            float last = 0, least = float.MaxValue;
            bool describe = true, fromDull = false;
            int dulls = 0, mirrors = 0, passes = 0;
            for (int bounce = 0; ; bounce++)
            {
                bool found = Rays.Intersect(new Ray3D(origin, direction), 0, Far, out var hit);
                if (last > 0) light += Cap(weight * Lamplight(from, fromFace, origin, direction, found ? hit.Distance : Far, last), bounce - 1);
                if (!found)
                {
                    var sky = Sky(direction);
                    light += Cap(weight * sky, bounce - 1);
                    if (describe) colors += seen * Vector3.Min(sky, Vector3.One);
                    return light;
                }

                var part = Parts[hit.Part];
                var material = Materials[hit.Part];
                var position = origin + direction * hit.Distance;
                var face = hit.Normal;
                var normal = Direction(part, hit, out var local, out var uv, out var vertexColor);
                // A sliver without area has no direction of its own.
                if (!(normal.LengthSquared() > .5f)) normal = -direction;
                if (!(face.LengthSquared() > .5f)) face = normal;
                if (Vector3.Dot(face, normal) < 0) face = -face;
                bool inside = Vector3.Dot(face, direction) > 0;
                if (inside) (face, normal) = (-face, -normal);
                var mesh = normal;
                if (Rounded && material.Edge > 0 && least >= 8 && PathEdges.Near(Edges, part.Edges, part.EdgeLength, local * part.EdgeScale))
                    normal = Round(part.Body, position, face, normal, material.Edge, inside, random);
                material.Color *= vertexColor;
                if (Surface != null)
                {
                    material = Surface(new(hit.Part, position, local, normal, mesh, direction, uv, vertexColor), material);
                    if (material.Normal != Vector3.Zero) normal = Facing(material.Normal, face);
                    if (material.Bump != Vector3.Zero)
                    {
                        var rise = inside ? -part.Turn(material.Bump) : part.Turn(material.Bump);
                        normal = Vector3.Normalize(normal - rise + normal * Vector3.Dot(rise, normal));
                    }
                }
                normal = Upright(normal, face, direction);

                light += Cap(weight * material.Emission, bounce - 1);
                float blur = 0;
                if (least < Soften) blur = .5f * MathF.Sqrt(1 - least / Soften);
                PathScattering.Basis(normal, out var right, out var up);
                var view = new Vector3(-Vector3.Dot(direction, right), -Vector3.Dot(direction, up), -Vector3.Dot(direction, normal));
                var coat = Vector3.UnitZ;
                if (material.Coat > 0 && material.CoatNormal != Vector3.Zero)
                {
                    coat = Upright(Facing(material.CoatNormal, face), face, direction);
                    coat = new(Vector3.Dot(coat, right), Vector3.Dot(coat, up), Vector3.Dot(coat, normal));
                }
                var flat = new Vector3(Vector3.Dot(face, right), Vector3.Dot(face, up), Vector3.Dot(face, normal));
                var surface = new PathScattering(material, view, coat, flat, inside, blur, Caustics || !fromDull, Tables);
                bool ends = bounce > Bounces || dulls > DullBounces || mirrors > MirrorBounces || passes > GlassBounces;
                if (describe)
                {
                    if (surface.Sharpness < .75f || ends)
                    {
                        colors += seen * surface.Albedo;
                        directions += normal;
                        describe = false;
                    }
                    else seen *= surface.Albedo;
                }
                if (ends) return light;

                float gap = 1e-5f * MathF.Max(MathF.Max(hit.Distance, MathF.Abs(position.X)), MathF.Max(MathF.Abs(position.Y), MathF.Abs(position.Z)));
                var outside = position + face * gap;
                var lampFace = surface.IsOpaque ? face : Vector3.Zero;
                var choice = random.Pair();
                var spot = random.Pair();
                int lamp = PickLamp(position, lampFace, choice.X, out float share);
                if (lamp >= 0)
                {
                    var at = Lamps[lamp].Pick(position, spot, out float density);
                    bool above = Vector3.Dot(at - position, face) > 0;
                    var start = above ? outside : position - face * gap;
                    var to = at - start;
                    float distance = to.Length();
                    to /= distance;
                    var relative = new Vector3(Vector3.Dot(to, right), Vector3.Dot(to, up), Vector3.Dot(to, normal));
                    // Both the mesh and its smooth form must agree on the side. Varnish has its own direction.
                    if (density > 0 && (above == relative.Z > 0 || above && surface.HasCoat))
                    {
                        var arrives = surface.Evaluate(relative, out float other);
                        density *= share;
                        arrives *= Lamps[lamp].Radiance * (Prefer(density, other) / density);
                        if (arrives.X + arrives.Y + arrives.Z > 0 && !Rays.Occluded(new Ray3D(start, to), 0, distance * .99999f)) light += Cap(weight * arrives, bounce);
                    }
                }

                if (!surface.Choose(choice.Y, random.Pair(), out var next, out var factor, out float chosen, out bool dull)) return light;
                direction = Vector3.Normalize(right * next.X + up * next.Y + normal * next.Z);
                bool over = Vector3.Dot(direction, face) > 0;
                if (over != next.Z > 0 && !(over && surface.HasCoat)) return light;
                weight *= factor;
                if (!over) passes++;
                else if (dull) dulls++;
                else mirrors++;
                fromDull = dull;
                origin = over ? outside : position - face * gap;
                (from, fromFace, last) = (position, lampFace, chosen);
                least = MathF.Min(least, chosen);
                // The denoiser needs the colors behind mirrors from all paths.
                if (bounce >= 2 && !describe)
                {
                    // Dark paths end by chance. The others get their light.
                    float keep = MathF.Min(1, MathF.Sqrt(MathF.Max(weight.X, MathF.Max(weight.Y, weight.Z))));
                    if (random.Next() >= keep) return light;
                    weight /= keep;
                }
            }
        }

        private float Shift(float random)
        {
            float x = random * Steps;
            int i = Math.Min((int)x, Steps - 1);
            return (Filter[i] + (Filter[i + 1] - Filter[i]) * (x - i)) * FilterWidth;
        }

        private Vector3 Cap(Vector3 light, int bounce)
        {
            float sum = light.X + light.Y + light.Z;
            // Not a number fails every comparison.
            if (!(sum <= float.MaxValue)) return Vector3.Zero;
            return bounce > 0 && sum > Limit ? light * (Limit / sum) : light;
        }

        /// <summary>The weight of a direction that both ways of choosing could find.</summary>
        private static float Prefer(float used, float other)
        {
            float ratio = other / used;
            return 1 / (1 + ratio * ratio);
        }

        private int PickLamp(Vector3 position, Vector3 face, float random, out float share)
        {
            float sum = 0;
            for (int i = 0; i < Lamps.Length; i++) sum += Lamps[i].Weigh(position, face);
            share = 0;
            if (!(sum > 0)) return -1;
            float rest = random * sum;
            int chosen = -1;
            for (int i = 0; i < Lamps.Length; i++)
            {
                float weight = Lamps[i].Weigh(position, face);
                if (weight <= 0) continue;
                chosen = i;
                share = weight / sum;
                if (rest < weight) break;
                rest -= weight;
            }
            return chosen;
        }

        /// <summary>Light of all lamps that a ray meets.</summary>
        private Vector3 Lamplight(Vector3 from, Vector3 face, Vector3 origin, Vector3 direction, float far, float last)
        {
            var sum = Vector3.Zero;
            float all = -1;
            for (int i = 0; i < Lamps.Length; i++)
            {
                if (!Lamps[i].Meets(origin, direction, far, out float distance)) continue;
                if (all < 0)
                {
                    all = 0;
                    for (int j = 0; j < Lamps.Length; j++) all += Lamps[j].Weigh(from, face);
                }
                float density = all > 0 ? Lamps[i].Weigh(from, face) / all * Lamps[i].Density(from, origin + direction * distance) : 0;
                sum += Lamps[i].Radiance * Prefer(last, density);
            }
            return sum;
        }

        /// <summary>The smooth normal of a mesh in the scene.</summary>
        private Vector3 Direction(in Part part, in MeshRayHit hit, out Vector3 local, out Vector2 uv, out Vector3 color)
        {
            int at = part.Indices + hit.FirstIndex;
            var a = Corners[part.Corners + Indices[at]];
            var b = Corners[part.Corners + Indices[at + 1]];
            var c = Corners[part.Corners + Indices[at + 2]];
            float v = hit.Coordinates.X, w = hit.Coordinates.Y, u = 1 - v - w;
            local = a.Position * u + b.Position * v + c.Position * w;
            uv = a.UV * u + b.UV * v + c.UV * w;
            color = a.Color * u + b.Color * v + c.Color * w;
            var normal = part.Turn(a.Normal * u + b.Normal * v + c.Normal * w);
            float length = normal.Length();
            return length > 1e-20f ? normal / length : hit.Normal;
        }

        /// <summary>Mix the directions of the surface nearby, so that an edge looks rounded. Points are chosen on three discs as in Alan King
        /// and others, "BSSRDF Importance Sampling" (2013).</summary>
        private Vector3 Round(int body, Vector3 position, Vector3 face, Vector3 normal, float radius, bool inside, in PathRandom random)
        {
            // Most edges of objects follow the axes. Discs that stand at an angle to them find edges on both sides more evenly.
            var right = new Vector3(face.Z - face.Y, face.X - face.Z, face.Y - face.X);
            right = right.LengthSquared() > 1e-6f ? Vector3.Normalize(right) : Vector3.Normalize(new Vector3(face.Z - face.Y, face.X + face.Z, -face.Y - face.X));
            var up = Vector3.Cross(face, right);
            var sum = Vector3.Zero;
            const int discs = 6;
            for (int i = 0; i < discs; i++)
            {
                var on = random.Pair((uint)i, discs);
                Vector3 n = face, t = right, b = up;
                float shareN = .5f, shareT = .25f, shareB = .25f, turn = 2 * MathF.PI;
                // Half of the discs face the surface, the others stand on it.
                if (on.X >= .75f) (n, b, shareN, shareB, turn) = (up, face, .25f, .5f, turn * (on.X * 4 - 3));
                else if (on.X >= .5f) (n, t, shareN, shareT, turn) = (right, face, .25f, .5f, turn * (on.X * 4 - 2));
                else turn *= on.X * 2;
                float r = radius * PathTables.Round(Tables, on.Y), height = MathF.Sqrt(MathF.Max(0, radius * radius - r * r));
                if (height < 1e-3f * radius) continue;
                var start = position + n * height + t * (r * MathF.Cos(turn)) + b * (r * MathF.Sin(turn));
                float near = 0;
                for (int k = 0; k < 4 && near < 2 * height; k++)
                {
                    if (!Rays.Intersect(new Ray3D(start, -n), near, 2 * height, out var hit)) break;
                    // Rounding may put a hit slightly before the start.
                    near = MathF.Max(near, hit.Distance) + 1e-5f * radius;
                    var part = Parts[hit.Part];
                    if (part.Body != body || !(hit.Normal.LengthSquared() > .5f)) continue;
                    float distance = (start - n * hit.Distance - position).Length();
                    if (distance < radius)
                    {
                        float pn = shareN * MathF.Abs(Vector3.Dot(n, hit.Normal)), pt = shareT * MathF.Abs(Vector3.Dot(t, hit.Normal)), pb = shareB * MathF.Abs(Vector3.Dot(b, hit.Normal));
                        float falls = (radius - distance) / (radius - r);
                        sum += Direction(part, hit, out _, out _, out _) * (pn / (pn * pn + pt * pt + pb * pb) * falls * falls * falls);
                    }
                }
            }
            if (inside) sum = -sum;
            float length = sum.Length();
            return length > 1e-12f ? sum / length : normal;
        }

        /// <summary>Either side of a surface may be given.</summary>
        private static Vector3 Facing(Vector3 normal, Vector3 face)
        {
            normal = Vector3.Normalize(normal);
            return Vector3.Dot(normal, face) < 0 ? -normal : normal;
        }

        /// <summary>Turn a normal so far that a mirror reflection of the view leaves the surface.</summary>
        private static Vector3 Upright(Vector3 normal, Vector3 face, Vector3 direction)
        {
            float needed = MathF.Min(.01f, -.9f * Vector3.Dot(direction, face));
            var mirrored = direction - normal * (2 * Vector3.Dot(direction, normal));
            float above = Vector3.Dot(mirrored, face);
            if (above >= needed && Vector3.Dot(direction, normal) < 0) return normal;
            mirrored = Vector3.Normalize(mirrored + face * (needed - above));
            var turned = Vector3.Normalize(mirrored - direction);
            return Vector3.Dot(direction, turned) < 0 ? turned : face;
        }
    }
}
