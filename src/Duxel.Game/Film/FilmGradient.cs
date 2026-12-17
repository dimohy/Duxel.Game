using Duxel.Core;

namespace Duxel.Game;

public readonly record struct FilmColorStop(float Position, UiColor Color);

/// <summary>Immutable color ramp. Positions are normalized to a shape's local axis or radius.</summary>
public sealed class FilmGradient
{
    private readonly FilmColorStop[] _stops;
    public FilmGradient(params ReadOnlySpan<FilmColorStop> stops)
    {
        if (stops.Length < 2 || stops[0].Position != 0 || stops[^1].Position != 1)
            throw new ArgumentException("Start at zero and finish at one.", nameof(stops));
        for (int i = 1; i < stops.Length; i++)
            if (!(stops[i].Position > stops[i-1].Position))
                throw new ArgumentException("Use strictly increasing color stops.", nameof(stops));
        _stops = stops.ToArray();
    }

    public UiColor Sample(float value)
    {
        if (!float.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value));
        if (value <= 0) return _stops[0].Color;
        if (value >= 1) return _stops[^1].Color;
        int i = 1;
        while (value > _stops[i].Position) ++i;
        var a = _stops[i-1];
        var b = _stops[i];
        return FilmCanvas.Lerp(a.Color, b.Color, (value - a.Position) / (b.Position - a.Position));
    }
}