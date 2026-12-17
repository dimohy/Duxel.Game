using Duxel.Core;
using StbImageSharp;

namespace Duxel.Game.Content;

/// <summary>One numbered PNG per scene frame. Check all headers and paths before any render,
/// then decode only the requested frame. Straight alpha is flattened over the scene background.</summary>
internal sealed class FilmSequence
{
    private readonly int _start;
    private readonly string[] _files;
    private readonly FilmFormat _source;
    internal bool IsProxy { get; }
    private readonly string[]? _hashes;
    private readonly UiColor _background;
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
            using var stream = FilmPlate.Open(_files[i], _hashes?[i]);
            FilmPlate.ValidatePng(stream, _source);
        }
    }

    public void Draw(UiOffscreenSurface surface, FilmSceneTime time)
    {
        var index = time.Frame.Index - _start;
        using var stream = FilmPlate.Open(_files[index], _hashes?[index]);
        var frame = Decode(stream, _source, _background);
        if (IsProxy)
            surface.Upscale(new(frame.Width, frame.Height, frame.Data));
        else
            frame.Data.AsSpan().CopyTo(surface.RgbaPixels);
    }

    // The MCP probe and normal playback share the PNG decode and alpha rules.
    internal static ImageResult Decode(Stream stream, FilmFormat source, UiColor background)
    {
        var frame = ImageResult.FromStream(stream, ColorComponents.RedGreenBlueAlpha);
        if (frame.Width != source.Width || frame.Height != source.Height)
            throw new InvalidDataException("The sequence size changed during rendering.");
        var bytes = frame.Data.AsSpan();
        for (int i = 0; i < bytes.Length; i += 4)
        {
            int a = bytes[i + 3];
            if (a == 255) continue;
            uint rgb = background.Rgba;
            for (int k = 0; k < 3; k++, rgb >>= 8)
                bytes[i + k] = (byte)((bytes[i + k] * a + (byte)rgb * (255 - a) + 127) / 255);
            bytes[i + 3] = 255;
        }
        return frame;
    }
}
