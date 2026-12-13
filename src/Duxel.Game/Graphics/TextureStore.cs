using Duxel.Core;

namespace Duxel.Game;

/// <summary>One texture cache per UI context. Create and release during a presentation pass.</summary>
public sealed class TextureStore : IDisposable
{
    private readonly UiImmediateContext _ui;
    private readonly Dictionary<string, UiImageTexture> _images = new(StringComparer.Ordinal);
    private bool _disposed;
    public int Count => _images.Count;
    public long ResidentPixelBytes { get; private set; }

    public TextureStore(UiImmediateContext ui) => _ui = ui ?? throw new ArgumentNullException(nameof(ui));

    public UiImageTexture Load(string path)
    {
        RequirePass();
        var key = Path.GetFullPath(path);
        if (_images.TryGetValue(key, out var found)) return found;
        return Upload(key, UiImageTexture.LoadFromFile(key, _ui.AllocateOwnedTextureId()));
    }

    public UiImageTexture Add(string name, UiImageData image)
    {
        RequirePass();
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (_images.ContainsKey(name)) throw new ArgumentException("Texture name is already in use.", nameof(name));
        return Upload(name, new(_ui.AllocateOwnedTextureId(), image.Width, image.Height, image.RgbaPixels));
    }

    private UiImageTexture Upload(string key, UiImageTexture image)
    {
        image.Prepare(_ui, UiImageEffects.Default);
        _images.Add(key, image);
        ResidentPixelBytes += 4L * image.Width * image.Height;
        return image;
    }

    public bool Unload(string nameOrPath)
    {
        RequirePass();
        if (!_images.Remove(nameOrPath, out var image) && !_images.Remove(Path.GetFullPath(nameOrPath), out image))
            return false;
        Release(image);
        return true;
    }

    private void RequirePass()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_ui.IsPresentationPass) throw new InvalidOperationException("Upload and release on the presentation pass.");
    }

    private void Release(UiImageTexture image)
    {
        _ui.QueueTextureUpdate(new(UiTextureUpdateKind.Destroy, image.TextureId,
            UiTextureFormat.Rgba8Unorm, 0, 0, ReadOnlyMemory<byte>.Empty));
        ResidentPixelBytes -= 4L * image.Width * image.Height;
    }

    public void Dispose()
    {
        if (_disposed) return;
        RequirePass();
        foreach (var image in _images.Values) Release(image);
        _images.Clear();
        _disposed = true;
    }
}
