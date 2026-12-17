using Duxel.App;
using Duxel.Core;

namespace Duxel.Game;

/// <summary>Overlap an incoming shot with its predecessor to play a transition. Times are absolute seconds.</summary>
public sealed record FilmShot(string Name, double Start, double End, UiSurfacePass? Transition = null);

public readonly record struct FilmSceneTime(FilmTime Frame, FilmShot Shot)
{
    public double Seconds => Frame.Seconds;
    public double LocalSeconds => Seconds - Shot.Start;
    public double Progress => LocalSeconds / (Shot.End - Shot.Start);
}

/// <summary>Evaluate at the supplied time. State changes belong in FilmSimulation, never in Draw.</summary>
public delegate void FilmDraw(UiOffscreenSurface target, FilmSceneTime time);

/// <summary>Optional stateful simulation, reset and advanced from tick zero for every seek or export.</summary>
public sealed record FilmSimulation(Action Reset, Action<GameTick> Update);

/// <summary>One validated timeline for preview, stills, frame sinks and MP4. A film owns reusable render targets.</summary>
public sealed partial class Film
{
    private readonly record struct Scene(FilmShot Shot, FilmDraw Draw);
    private readonly Scene[] _scenes;
    private readonly FilmSimulation? _simulation;
    private readonly UiSurfacePass? _post;
    private readonly UiOffscreenSurface _first;
    private UiOffscreenSurface? _second, _transition, _filtered;
    private readonly float[] _samples;
    private int _rendering;
    public FilmFormat Format { get; }
    public FilmAudio Audio { get; }
    public FilmCaptions? Captions { get; }
    /// <summary>A timeline with upscaled draft plates is restricted to still previews.</summary>
    public bool UsesProxyPlates { get; init; }
    /// <summary>Diffuse the composited image in linear light before painting typography.</summary>
    public UiBloom? Bloom { get; init; }
    /// <summary>Graphics on the final image, independent of scene overlap. Called before spoken captions.</summary>
    public Action<UiOffscreenSurface, FilmTime>? Overlay { get; init; }

    public Film(FilmFormat format, ReadOnlySpan<FilmShot> shots, IReadOnlyDictionary<string, FilmDraw> scenes,
        FilmAudio? audio = null, FilmCaptions? captions = null, FilmSimulation? simulation = null, UiSurfacePass? post = null)
    {
        ArgumentNullException.ThrowIfNull(format);
        ArgumentNullException.ThrowIfNull(scenes);
        if (shots.IsEmpty) throw new ArgumentException("The film needs at least one shot.", nameof(shots));
        _scenes = new Scene[shots.Length];
        for (int i = 0; i < shots.Length; i++)
        {
            var shot = shots[i];
            ArgumentNullException.ThrowIfNull(shot);
            if (string.IsNullOrWhiteSpace(shot.Name) || !scenes.TryGetValue(shot.Name, out var draw) || draw == null)
                throw new ArgumentException($"No renderer registered for shot {i} ({shot.Name}).", nameof(scenes));
            if (!(shot.Start >= 0 && shot.End > shot.Start && shot.End <= format.Duration) ||
                FirstFrame(shot.Start, format.FrameRate) >= FirstFrame(shot.End, format.FrameRate))
                throw new ArgumentException($"Shot {shot.Name} has an invalid or empty time range.", nameof(shots));
            if (i == 0 ? shot.Start != 0 : shot.Start <= shots[i - 1].Start ||
                shot.Start > shots[i - 1].End || shot.End <= shots[i - 1].End ||
                (i > 1 && shot.Start < shots[i - 2].End))
                throw new ArgumentException($"Gap, out-of-order shot or triple overlap at {shot.Name}.", nameof(shots));
            if (shot.Transition != null && (i == 0 || shot.Start >= shots[i - 1].End))
                throw new ArgumentException($"Transition into {shot.Name} needs an overlap.", nameof(shots));
            _scenes[i] = new(shot, draw);
        }
        if (shots[^1].End != format.Duration)
            throw new ArgumentException("The last shot must end at the film duration.", nameof(shots));
        if (captions != null && captions.Format != format)
            throw new ArgumentException("Caption size or timing does not match the film.", nameof(captions));
        if (simulation != null && (simulation.Reset == null || simulation.Update == null))
            throw new ArgumentException("A simulation needs both reset and update.", nameof(simulation));
        Format = format;
        Audio = audio ?? FilmAudio.Silence;
        Audio.Validate(format.AudioFrames);
        Captions = captions;
        _simulation = simulation;
        _post = post;
        _first = NewSurface();
        _samples = new float[2 * ((FilmFormat.SampleRate + format.FrameRate - 1) / format.FrameRate)];
    }

    // Use the same comparison as Render. Ceiling((31 / 30d) * 30) can lose a whole frame.
    private static long FirstFrame(double seconds, int rate)
    {
        long before = (long)(seconds * rate);
        return (double)before / rate < seconds ? before + 1 : before;
    }

    private UiOffscreenSurface NewSurface() => new(Format.Width, Format.Height);

    /// <summary>Return an independent image that can be uploaded as a Duxel texture or retained across renders.</summary>
    public UiImageData Preview(int frame, CancellationToken cancellation = default)
    {
        UiImageData image = default;
        DrawFrames(frame, 1, value => image = value.Image.Snapshot(), cancellation);
        return image;
    }

    public void SavePng(string path, int frame, CancellationToken cancellation = default) =>
        DuxelFrameCapture.SavePng(path, Preview(frame, cancellation));

    /// <summary>Block until the sink consumes each frame. No presentation clock, dropped frames or unbounded queue.</summary>
    public void Render(int start, int count, FilmSink sink, CancellationToken cancellation = default)
    {
        RequireOriginals();
        DrawFrames(start, count, sink, cancellation);
    }

    private void RequireOriginals()
    {
        if (UsesProxyPlates)
            throw new InvalidOperationException("This preview uses lower-resolution plates. Bake at the target resolution before rendering.");
    }

    private void DrawFrames(int start, int count, FilmSink sink, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(sink);
        Format.CheckRange(start, count);
        cancellation.ThrowIfCancellationRequested();
        if (Interlocked.Exchange(ref _rendering, 1) != 0)
            throw new InvalidOperationException("A film cannot be rendered concurrently or recursively.");
        int i = start;
        try
        {
            var clock = new FixedStepClock(Format.TickRate, 1 + Format.TickRate / Format.FrameRate);
            bool Step(GameTick tick)
            {
                _simulation!.Update(tick);
                return true;
            }
            Func<GameTick, bool> update = Step;
            _simulation?.Reset();
            int shot = 0;
            for (i = _simulation == null ? start : 0; i < start + count; i++)
            {
                cancellation.ThrowIfCancellationRequested();
                if (i >= start)
                {
                    var time = Format.At(i);
                    while (shot + 1 < _scenes.Length && time.Seconds >= _scenes[shot + 1].Shot.Start) shot++;
                    var image = Compose(shot, time);
                    var stereo = _samples.AsSpan(0, 2 * time.SampleCount);
                    Audio.Mix(time.FirstSample, stereo);
                    cancellation.ThrowIfCancellationRequested();
                    sink(new(time, image.View, stereo));
                }
                if (_simulation != null)
                {
                    clock.Advance(1d / Format.FrameRate, update);
                    if (clock.Ticks != Format.TicksAt(i + 1) || clock.DroppedTicks != 0)
                        throw new InvalidOperationException("Simulation and video clocks diverged.");
                }
            }
        }
        catch (Exception error) when (error is not OperationCanceledException && error is not FilmFrameException)
        {
            throw new FilmFrameException(i, error);
        }
        finally { Volatile.Write(ref _rendering, 0); }
    }

    private UiOffscreenSurface Compose(int index, FilmTime time)
    {
        var current = _scenes[index];
        var output = _first;
        _first.Clear(new UiColor(0, 0, 0));
        if (index > 0 && time.Seconds < _scenes[index - 1].Shot.End)
        {
            var previous = _scenes[index - 1];
            _second ??= NewSurface();
            _second.Clear(new UiColor(0, 0, 0));
            previous.Draw(_first, new(time, previous.Shot));
            current.Draw(_second, new(time, current.Shot));
            var mix = (float)((time.Seconds - current.Shot.Start) / (previous.Shot.End - current.Shot.Start));
            output = _transition ??= NewSurface();
            output.Composite(_first, _second, time.Seconds, mix, current.Shot.Transition ?? UiOffscreenSurface.Dissolve);
        }
        else current.Draw(_first, new(time, current.Shot));
        if (_post != null)
        {
            _filtered ??= NewSurface();
            _filtered.Composite(output, output, time.Seconds, 0, _post);
            output = _filtered;
        }
        Bloom?.Apply(output);
        Overlay?.Invoke(output, time);
        Captions?.Draw(output, time.Index);
        return output;
    }
}
