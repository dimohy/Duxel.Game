using System.Numerics;
using Duxel.Core;

namespace Duxel.Game.Content;

// The rasterizer stays on the CPU. With a graphics adapter it only notes which points are visible, and loops light them in chunks
// while it goes on.
internal sealed partial class FilmLighting
{
    /// <summary>A visible point of a surface.</summary>
    private struct Sample
    {
        public Vector3 Position;
        public int Surface;
        public Vector3 Normal;
        public int Variant;
        public Vector3 Face, Color;
        public Vector2 UV;
    }

    /// <summary>Points that one thread collects, numbered from First.</summary>
    private sealed class Chunk(int size)
    {
        public readonly GpuArray<Sample> Samples = new(size);
        public GpuArray<Vector4>? Tangents;
        public int Count, First;
    }

    /// <summary>The light of points with consecutive numbers.</summary>
    private sealed class Page
    {
        public const int Size = 1 << 18;
        public readonly GpuArray<Vector3> Light = new(Size);
        public readonly Vector3[] Values = new Vector3[Size];
    }

    /// <summary>What the last frame has left. All scenes of a film use the same storage in turn, and it goes with the last of them.</summary>
    private sealed class Store
    {
        private static readonly WeakReference<Store?> Shared = new(null);
        public readonly Lock Gate = new();
        public readonly List<Chunk> Chunks = [];
        public readonly List<Page> Pages = [];
        public int[]? Newest;

        public static Store Open()
        {
            lock (Shared)
            {
                if (!Shared.TryGetTarget(out var store)) Shared.SetTarget(store = new());
                return store;
            }
        }
    }

    private const int LargestChunk = 16384, RaysPerChunk = 1 << 20;
    private readonly Store _store = Store.Open();
    private readonly List<Chunk> _chunks = [];
    private readonly List<Page> _pages = [];
    private readonly Action<int> _shade;
    private ThreadLocal<Chunk?> _open = new();
    private int _chunkSize, _numbered;
    /// <summary>One more than the number of the last point of each pixel. Zero if the rasterizer has finished the pixel itself.</summary>
    private int[] _newest = [];
    private bool _records;

    // What the loop reads and writes.
    private GpuArray<Sample>? _samples;
    private readonly GpuArray<Vector4> _emptyTangents = new(ReadOnlySpan<Vector4>.Empty);
    private GpuArray<Vector4>? _sampleTangents;
    private GpuArray<Vector3>? _result;
    private int _first;
    private Vector3 _eye;
    /// <summary>Only the adapter has this number. When it is lost in the middle of a frame, so is the first light of that frame.</summary>
    private readonly GpuArray<int> _mark = new(1);

    /// <summary>Call before the visible surfaces are drawn, and EndLight after them.</summary>
    public void BeginLight(UiOffscreenSurface target, Vector3 eye)
    {
        // Something is left here after a frame that failed.
        _chunks.Clear();
        _pages.Clear();
        if (_texels is { IsLost: true }) _texels = null;
        _records = _rays != null && Gpu.IsAvailable && (_texels ??= Texels()) != null;
        if (!_records) return;
        _mark.CopyFrom([1]);
        _stride = target.Width;
        _eye = eye;
        int paths = _hemisphere.Length / Variants * (_glossy ? 2 : 1);
        int rays = paths * _bounces * (1 + _lights.Length) + _lights.Sum(light => Math.Max(1, light.Samples));
        if (_diffusion.Length > 0)
            rays += _surfaces.Max(surface => surface.Scatter.Count * (1 + _lights.Length));
        _chunkSize = 1 << BitOperations.Log2((uint)Math.Clamp(RaysPerChunk / rays, 256, LargestChunk));
        _open.Dispose();
        _open = new();
        _numbered = 0;
        int size = target.Width * target.Height;
        lock (_store.Gate) (_newest, _store.Newest) = (_store.Newest ?? [], null);
        if (_newest.Length == size) Array.Clear(_newest);
        else _newest = new int[size];
    }

    public void EndLight(UiOffscreenSurface target)
    {
        if (!_records) return;
        foreach (var chunk in _chunks) Flush(chunk);
        _records = false;
        foreach (var page in _pages) page.Light.CopyTo(page.Values);
        // The loops may have gone on after a reset that another one has noticed.
        if (_mark.IsLost) throw new InvalidOperationException("The graphics adapter was reset while the light of this frame was calculated.");
        Parallel.For(0, target.Height, y =>
        {
            int first = y * _stride;
            var row = target.Colors.Slice(first, _stride);
            for (int x = 0; x < row.Length; x++)
            {
                int number = _newest[first + x] - 1;
                if (number >= 0) row[x] = UiOffscreenSurface.Pack(Output(first + x, _pages[number / Page.Size].Values[number % Page.Size]));
            }
        });
        lock (_store.Gate)
        {
            _store.Chunks.AddRange(_chunks);
            _store.Pages.AddRange(_pages);
            _store.Newest = _newest;
        }
        _chunks.Clear();
        _pages.Clear();
        _newest = [];
    }

    private void Record(in Sample sample, int pixel, Vector4 tangent)
    {
        var chunk = _open.Value ??= Rent();
        if (chunk.Count == 0) chunk.First = Interlocked.Add(ref _numbered, _chunkSize) - _chunkSize;
        chunk.Samples[chunk.Count] = sample;
        if (_tangents.Length != 0) (chunk.Tangents ??= new(_chunkSize))[chunk.Count] = tangent;
        _newest[pixel] = chunk.First + ++chunk.Count;
        if (chunk.Count == _chunkSize) Flush(chunk);
    }

    private Chunk Rent()
    {
        lock (_store.Gate)
        {
            int free = _store.Chunks.FindLastIndex(chunk => chunk.Samples.Length == _chunkSize);
            var chunk = free < 0 ? new(_chunkSize) : _store.Chunks[free];
            if (free >= 0) _store.Chunks.RemoveAt(free);
            chunk.Count = 0;
            _chunks.Add(chunk);
            return chunk;
        }
    }

    private void Flush(Chunk chunk)
    {
        if (chunk.Count == 0) return;
        lock (_store.Gate)
        {
            while (_pages.Count <= chunk.First / Page.Size)
            {
                int free = _store.Pages.Count - 1;
                var page = free < 0 ? new() : _store.Pages[free];
                if (free >= 0) _store.Pages.RemoveAt(free);
                if (page.Light.IsLost) page.Light.Clear();
                _pages.Add(page);
            }
            _samples = chunk.Samples;
            _sampleTangents = _tangents.Length == 0 ? _emptyTangents : chunk.Tangents;
            _result = _pages[chunk.First / Page.Size].Light;
            _first = chunk.First % Page.Size;
            Gpu.For(chunk.Count, _shade);
        }
        chunk.Count = 0;
    }

    private void ShadeSample(int index)
    {
        ref readonly var sample = ref _samples![index];
        var tangent = _surfaces[sample.Surface].Anisotropy > 0 ? _sampleTangents![index] : default;
        _result![_first + index] = Illuminate(sample, _eye, tangent);
    }
}
