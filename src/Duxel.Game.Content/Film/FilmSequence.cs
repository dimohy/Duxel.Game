using System.Buffers;
using System.Runtime.InteropServices;
using Duxel.Core;
using StbImageSharp;

namespace Duxel.Game.Content;

/// <summary>One numbered PNG per scene frame. Check all headers and paths before any render, then decode only the requested
/// frame after comparing it with its hash. Straight alpha is flattened over the scene background.</summary>
internal sealed class FilmSequence
{
    private readonly int _start;
    private readonly string[] _files;
    private readonly FilmFormat _source;
    internal bool IsProxy { get; }
    private readonly string[]? _hashes;
    private readonly UiColor _background;
    private byte[]? _proxy;
    internal IReadOnlyDictionary<string, FilmPanelKey[]>? Anchors { get; }

    public FilmSequence(FilmProject project, FilmScene scene, FilmFormat format)
    {
        _start = scene.Start;
        _source = format;
        _background = FilmProject.Color(scene.Background);
        ArgumentOutOfRangeException.ThrowIfNegative(scene.FirstImage);
        _files = new string[scene.End - scene.Start];
        if (scene.Plate != null)
        {
            var (folder, hashes, anchors, source) = FilmPlate.Resolve(project.PlateRoot ??
                throw new InvalidOperationException("Mount the project's plate root to render a baked shot."),
                project.Asset(scene.Plate), scene, format, project.AllowProxyPlates);
            _source = source;
            IsProxy = _source.Width != format.Width;
            Anchors = anchors;
            _hashes = hashes.AsSpan(scene.FirstImage, _files.Length).ToArray();
            for (int i = 0; i < _files.Length; ++i) _files[i] = FilmPlate.FramePath(folder, scene.FirstImage + i);
        }
        else
        {
            for (int i = 0; i < _files.Length; i++)
                _files[i] = project.Asset(FormattableString.Invariant($"{scene.Sequence}/{checked(scene.FirstImage + i):D6}.png"));
        }
        for (int i = 0; i < _files.Length; i++)
        {
            using var stream = FilmPlate.Open(_files[i]);
            FilmPlate.ValidatePng(stream, _source);
        }
    }

    public void Draw(UiOffscreenSurface surface, FilmSceneTime time)
    {
        var index = time.Frame.Index - _start;
        if (!IsProxy)
        {
            Decode(_files[index], _hashes?[index], _source, _background, surface.RgbaPixels);
            return;
        }
        _proxy ??= new byte[_source.Width * _source.Height * 4];
        Decode(_files[index], _hashes?[index], _source, _background, _proxy);
        surface.Upscale(new(_source.Width, _source.Height, _proxy));
    }

    // The MCP probe and normal playback share the PNG decode and alpha rules.
    internal static void Decode(string path, string? hash, FilmFormat source, UiColor background, Span<byte> rgba)
    {
        var pixels = MemoryMarshal.Cast<byte, uint>(rgba);
        var (file, length) = FilmPlate.Read(path, hash);
        try
        {
            if (!FilmPng.TryRead(file.AsSpan(0, length), source.Width, source.Height, pixels))
            {
                var frame = ImageResult.FromStream(new MemoryStream(file, 0, length), ColorComponents.RedGreenBlueAlpha);
                if (frame.Width != source.Width || frame.Height != source.Height)
                    throw new InvalidDataException("The sequence size changed during rendering.");
                frame.Data.CopyTo(rgba);
            }
        }
        finally { ArrayPool<byte>.Shared.Return(file); }

        const uint opaque = 0xff000000;
        for (int at; (at = pixels.IndexOfAnyExceptInRange(opaque, uint.MaxValue)) >= 0; pixels = pixels[at..])
            for (; at < pixels.Length && pixels[at] < opaque; at++)
            {
                uint p = pixels[at], a = p >> 24, rgb = background.Rgba, blend = opaque;
                for (int shift = 0; shift < 24; shift += 8)
                    blend |= ((p >> shift & 255) * a + (rgb >> shift & 255) * (255 - a) + 127) / 255 << shift;
                pixels[at] = blend;
            }
    }
}
