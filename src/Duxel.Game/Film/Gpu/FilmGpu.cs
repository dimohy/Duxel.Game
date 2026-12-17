using System.Numerics;
using System.Runtime.InteropServices;
using Duxel.Core;

namespace Duxel.Game;

public enum FilmBlend { Replace, Over, Add }
public enum FilmPrimitive { Triangles, Points, Lines, TriangleStrip }
public enum FilmRowOrder { TopFirst, BottomFirst }

/// <summary>Offscreen OpenGL 3.3 for trusted film scripts. Programs, textures and targets are owned
/// by one device. Create them once and reuse them for all shots. Dispose on the render thread.</summary>
public sealed unsafe partial class FilmGpu : IDisposable
{
    private const uint Framebuffer = 0x8D40, Color = 0x8CE0, Depth = 0x8D00, Renderbuffer = 0x8D41;
    private const uint Texture2D = 0x0DE1, Rgba = 0x1908, UnsignedByte = 0x1401;
    private const uint ColorBit = 0x4000, DepthBit = 0x0100;
    private const int Rgba8 = 0x8058, Rgba16f = 0x881A;
    private readonly FilmGlContext _context;
    private readonly FilmGl _gl;
    private readonly int _maxSide, _maxSamples, _units;
    private Target? _destination;
    private byte[]? _line;

    public string Renderer { get; }
    public string Version { get; }

    public FilmGpu()
    {
        _context = FilmGlContext.Open();
        try
        {
            _gl = new(_context);
            int major = Limit(0x821B), minor = Limit(0x821C);
            if (major < 3 || major == 3 && minor < 3)
                throw new PlatformNotSupportedException("The film renderer needs OpenGL 3.3 or later.");
            Renderer = Marshal.PtrToStringUTF8((nint)_gl.GetString(0x1F01))!;
            Version = Marshal.PtrToStringUTF8((nint)_gl.GetString(0x1F02))!;
            _maxSide = Math.Min(Limit(0x0D33), Limit(0x84E8));
            _maxSamples = Limit(0x8D57);
            _units = Limit(0x8872);
            _gl.PixelStorei(0x0CF5, 1);
            _gl.PixelStorei(0x0D05, 1);
            _gl.Enable(0x8642); // GL_PROGRAM_POINT_SIZE
            if ((Limit(0x9126) & 1) == 0)
                throw new PlatformNotSupportedException("The film renderer needs the OpenGL core profile.");
            Check("initialize");
        }
        catch
        {
            _context.Dispose();
            throw;
        }
    }

    public void Dispose() => _context.Dispose();

    private int Limit(uint key)
    {
        int result;
        _gl.GetIntegerv(key, &result);
        return result;
    }

    private void Check(string stage)
    {
        uint status = _gl.GetError();
        if (status != 0) throw new InvalidOperationException($"OpenGL 0x{status:X} during {stage}.");
    }

    private void Size(int width, int height)
    {
        _context.Check();
        if (width <= 0 || width > _maxSide || height <= 0 || height > _maxSide)
            throw new ArgumentOutOfRangeException(nameof(width), $"Use nonempty textures up to {_maxSide} pixels per axis.");
    }

    public sealed class Texture
    {
        internal readonly FilmGpu Owner;
        internal readonly uint Id;
        public int Width { get; }
        public int Height { get; }

        internal Texture(FilmGpu owner, uint id, int w, int h) => (Owner, Id, Width, Height) = (owner, id, w, h);
    }

    public sealed class Target
    {
        internal readonly FilmGpu Owner;
        internal readonly uint Id;
        internal readonly Texture? Attachment;
        public int Width { get; }
        public int Height { get; }
        public int Samples { get; }
        public bool HasDepth { get; }
        public bool HighDynamicRange { get; }
        public Texture Image => Attachment ?? throw new InvalidOperationException("Resolve the multisample image first.");

        internal Target(FilmGpu owner, uint id, int w, int h, int samples, bool depth, bool hdr, Texture? texture)
        {
            (Owner, Id, Width, Height, Samples, HasDepth, HighDynamicRange, Attachment) =
                (owner, id, w, h, samples, depth, hdr, texture);
        }
    }

    /// <summary>One byte per pixel for a red channel mask, or four for RGBA. The first row maps to v=0.</summary>
    public Texture Upload(int width, int height, ReadOnlySpan<byte> pixels, bool singleChannel = false,
        bool repeatX = false, bool repeatY = false, bool mipmaps = false)
    {
        Size(width, height);
        if (pixels.Length != (long)width * height * (singleChannel ? 1 : 4))
            throw new ArgumentException("Incorrect source texture size.", nameof(pixels));
        fixed (byte* data = pixels)
            return Allocate(width, height, singleChannel ? 0x8229 : Rgba8, data, repeatX, repeatY, mipmaps);
    }

    private Texture Allocate(int w, int h, int format, byte* data, bool repeatX, bool repeatY, bool mipmaps)
    {
        uint texture;
        _gl.GenTextures(1, &texture);
        _gl.BindTexture(Texture2D, texture);
        _gl.TexImage2D(Texture2D, 0, format, w, h, 0, format == 0x8229 ? 0x1903u : Rgba, UnsignedByte, data);
        _gl.TexParameteri(Texture2D, 0x2802, repeatX ? 0x2901 : 0x812F);
        _gl.TexParameteri(Texture2D, 0x2803, repeatY ? 0x2901 : 0x812F);
        _gl.TexParameteri(Texture2D, 0x2801, mipmaps ? 0x2703 : 0x2601);
        _gl.TexParameteri(Texture2D, 0x2800, 0x2601);
        if (mipmaps) _gl.GenerateMipmap(Texture2D);
        _gl.BindTexture(Texture2D, 0);
        Check("texture allocation");
        return new(this, texture, w, h);
    }

    /// <summary>Draw to a texture, or use a multisample buffer and Resolve before sampling or reading.</summary>
    public Target CreateTarget(int width, int height, bool hdr = false, bool depth = false, int samples = 1)
    {
        Size(width, height);
        if (samples < 1 || samples > _maxSamples || !int.IsPow2(samples))
            throw new ArgumentOutOfRangeException(nameof(samples));
        uint framebuffer;
        _gl.GenFramebuffers(1, &framebuffer);
        _gl.BindFramebuffer(Framebuffer, framebuffer);
        int format = hdr ? Rgba16f : Rgba8;
        Texture? texture = null;
        try
        {
            if (samples == 1)
            {
                texture = Allocate(width, height, format, null, false, false, false);
                _gl.FramebufferTexture2D(Framebuffer, Color, Texture2D, texture.Id, 0);
            }
            else Attach(Color, (uint)format);
            if (depth) Attach(Depth, 0x81A6);
            Check("framebuffer allocation");
            if (_gl.CheckFramebufferStatus(Framebuffer) != 0x8CD5)
                throw new InvalidOperationException("The driver rejected this combination of format, depth and samples.");
            return new(this, framebuffer, width, height, samples, depth, hdr, texture);
        }
        finally
        {
            _gl.BindFramebuffer(Framebuffer, _destination?.Id ?? 0);
        }

        void Attach(uint target, uint storage)
        {
            uint buffer;
            _gl.GenRenderbuffers(1, &buffer);
            _gl.BindRenderbuffer(Renderbuffer, buffer);
            _gl.RenderbufferStorageMultisample(Renderbuffer, samples == 1 ? 0 : samples, storage, width, height);
            _gl.FramebufferRenderbuffer(Framebuffer, target, Renderbuffer, buffer);
        }
    }

    private void Validate(Target target)
    {
        _context.Check();
        if (target.Owner != this) throw new ArgumentException("Target belongs to another GPU.", nameof(target));
    }

    /// <summary>A null clear color preserves the previous color and depth for a later pass.</summary>
    public void Begin(Target target, Vector4? clear = null)
    {
        Validate(target);
        _destination = target;
        _gl.BindFramebuffer(Framebuffer, target.Id);
        _gl.Viewport(0, 0, target.Width, target.Height);
        if (clear is { } color)
        {
            _gl.ClearColor(color.X, color.Y, color.Z, color.W);
            _gl.Clear(ColorBit | (target.HasDepth ? DepthBit : 0));
        }
        Check("begin pass");
    }

    public void Resolve(Target source, Target destination)
    {
        Validate(source);
        Validate(destination);
        int w = source.Width, h = source.Height;
        if (source == destination || destination.Samples != 1 || destination.Width != w ||
            destination.Height != h || destination.HighDynamicRange != source.HighDynamicRange)
            throw new ArgumentException("Resolve to a separate single-sample target with the same dimensions and color format.");
        _gl.BindFramebuffer(0x8CA8, source.Id);
        _gl.BindFramebuffer(0x8CA9, destination.Id);
        _gl.BlitFramebuffer(0, 0, w, h, 0, 0, w, h, ColorBit, 0x2600);
        _gl.BindFramebuffer(Framebuffer, _destination?.Id ?? 0);
        Check("resolve");
    }

    /// <summary>Copy RGBA after all lighting and post-processing. Specify which edge of the film is GL row zero.</summary>
    public void Read(Target source, UiOffscreenSurface surface, FilmRowOrder order)
    {
        Validate(source);
        if (source.Width != surface.Width || source.Height != surface.Height || source.Samples != 1 ||
            source.HighDynamicRange || !Enum.IsDefined(order))
            throw new ArgumentException("Read a matching, resolved RGBA8 frame in the required row order.");
        var dest = surface.RgbaPixels;
        _gl.BindFramebuffer(0x8CA8, source.Id);
        fixed (byte* bytes = dest)
            _gl.ReadPixels(0, 0, source.Width, source.Height, Rgba, UnsignedByte, bytes);
        _gl.BindFramebuffer(Framebuffer, _destination?.Id ?? 0);
        Check("readback");
        surface.Depth.Fill(1);
        if (order == FilmRowOrder.TopFirst) return;
        int stride = checked(4 * source.Width);
        if (_line?.Length != stride) _line = new byte[stride];
        for (int y = 0; y < source.Height / 2; ++y)
        {
            var a = dest.Slice(y * stride, stride);
            var b = dest.Slice((source.Height - 1 - y) * stride, stride);
            a.CopyTo(_line);
            b.CopyTo(a);
            _line.CopyTo(b);
        }
    }
}
