using System.Numerics;
using Duxel.Core;
using Duxel.Game.Content;

namespace Duxel.Game.PathTracing;

/// <summary>Draws the frames of a film scene with a <see cref="PathTracer"/>: samples, motion blur, denoising and view colors. Give
/// <see cref="Draw"/> to <see cref="FilmProject.Create"/> as the renderer of a scene.</summary>
public sealed class FilmPathTracer : IDisposable
{
    private readonly Action<PathTracer, double> _pose;
    private readonly Vector3[] _color, _albedo, _normal;
    private readonly GpuArray<Vector3> _shown;
    private FilmDenoiser? _denoiser;

    /// <param name="pose">Shows the scene at a time in seconds since its shot began. It calls <see cref="PathTracer.Begin"/>,
    /// <see cref="PathTracer.Add"/> and <see cref="PathTracer.End"/>, and may set the camera and the lights. With motion blur it runs
    /// several times for every frame.</param>
    public FilmPathTracer(int width, int height, Action<PathTracer, double> pose)
    {
        ArgumentNullException.ThrowIfNull(pose);
        _pose = pose;
        Tracer = new(width, height);
        (_color, _albedo, _normal) = (new Vector3[width * height], new Vector3[width * height], new Vector3[width * height]);
        _shown = new(width * height);
    }

    /// <summary>For the settings that stay the same in all frames.</summary>
    public PathTracer Tracer { get; }

    /// <summary>Samples for every pixel. With <see cref="Noise"/> the most.</summary>
    public int Samples { get; set; } = 256;

    /// <summary>Pixels with less noise than this stop early, see <see cref="PathTracer.Render(int, float)"/>. Zero gives every pixel all
    /// samples. Motion blur always does.</summary>
    public float Noise { get; set; } = .03f;

    /// <summary>The share of a frame that the shutter is open, for motion blur. .5 looks like cinema. Zero shows a single moment. The time
    /// of the frame is the middle. Moments before the scene show its beginning.</summary>
    public float Shutter { get; set; }

    /// <summary>How many moments of a frame are mixed for motion blur. Fast objects need more, or their single images show.</summary>
    public int Moments { get; set; } = 32;

    /// <summary>Remove the rest of the noise. It needs Open Image Denoise, see <see cref="FilmDenoiser"/>.</summary>
    public bool Denoise { get; set; }

    /// <summary>Turns linear light into sRGB. The function runs on the graphics adapter under the rules of <see cref="Gpu"/>.</summary>
    public Func<Vector3, Vector3> View { get; set; } = light => FilmView.AgX(light);

    /// <summary>Draw one frame of a scene.</summary>
    public void Draw(UiOffscreenSurface target, FilmSceneTime time) =>
        Draw(target, time.LocalSeconds, 1.0 / time.Frame.Format.FrameRate);

    /// <param name="seconds">Since the scene began.</param>
    /// <param name="duration">Of a frame, in seconds.</param>
    public void Draw(UiOffscreenSurface target, double seconds, double duration)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (target.Width != Tracer.Width || target.Height != Tracer.Height) throw new ArgumentException("The target must have the size of the path tracer.");
        if (!(Shutter is >= 0 and <= 1)) throw new InvalidOperationException("The shutter is open for a share of the frame between 0 and 1.");
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(Samples);
        // A missing library should not cost a whole picture.
        if (Denoise) _denoiser ??= new();
        Tracer.Restart();
        if (Shutter > 0)
        {
            int moments = Math.Clamp(Moments, 1, Samples);
            for (int i = 0; i < moments; i++)
            {
                _pose(Tracer, Math.Max(Math.Min(0, seconds), seconds + ((i + .5) / moments - .5) * Shutter * duration));
                Tracer.Render(Samples * (i + 1) / moments - Samples * i / moments);
            }
        }
        else
        {
            _pose(Tracer, seconds);
            if (Noise > 0) Tracer.Render(Samples, Noise);
            else Tracer.Render(Samples);
        }
        if (Denoise)
        {
            Tracer.CopyTo(_color, _albedo, _normal);
            _denoiser!.Apply(_color, _albedo, _normal, Tracer.Width, Tracer.Height, noisyGuides: true);
        }
        else Tracer.CopyTo(_color);
        _shown.CopyFrom(_color);
        var (shown, view) = (_shown, View);
        Gpu.For(shown.Length, i => shown[i] = view(shown[i]));
        var color = shown.Values;
        var pixels = target.Colors;
        for (int i = 0; i < pixels.Length; i++)
        {
            var c = Vector3.Clamp(color[i], Vector3.Zero, Vector3.One) * 255 + new Vector3(.5f);
            pixels[i] = new((byte)c.X, (byte)c.Y, (byte)c.Z);
        }
    }

    public void Dispose()
    {
        Tracer.Dispose();
        _shown.Dispose();
        _denoiser?.Dispose();
    }
}
