using System.Numerics;
using Duxel.Core;

namespace Duxel.Game;

/// <summary>One immutable sample of the game's environment. Directions point from the scene toward
/// each source. Use the sky direction for reflections and the independent shadow direction for casters.
/// Wave time is elapsed game time from a shared epoch. The frame never advances its own clock.</summary>
public readonly struct EnvironmentFrame3D
{
    public Vector3 ToSun { get; }
    public Vector3 ToMoon { get; }
    public Vector3 ToShadowLight { get; }
    public Vector2 Wind { get; }
    public double OriginX { get; }
    public double OriginZ { get; }
    public TimeSpan WaveTime { get; }
    public float WavePhase { get; }
    private readonly Vector2 _waterOffset;

    public EnvironmentFrame3D(Vector3 toSun, Vector3 toMoon, Vector3 toShadowLight, Vector2 wind,
        TimeSpan waveTime, TimeSpan wavePeriod, double originX, double originZ)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(wavePeriod, TimeSpan.Zero);
        if (!float.IsFinite(wind.LengthSquared())) throw new ArgumentOutOfRangeException(nameof(wind));
        if (!double.IsFinite(originX)) throw new ArgumentOutOfRangeException(nameof(originX));
        if (!double.IsFinite(originZ)) throw new ArgumentOutOfRangeException(nameof(originZ));
        ToSun = Direction(toSun, nameof(toSun));
        ToMoon = Direction(toMoon, nameof(toMoon));
        ToShadowLight = Direction(toShadowLight, nameof(toShadowLight));
        Wind = wind;
        WaveTime = waveTime;
        long ticks = waveTime.Ticks % wavePeriod.Ticks;
        if (ticks < 0) ticks += wavePeriod.Ticks;
        WavePhase = Math.Min(MathF.BitDecrement(1), (float)((double)ticks / wavePeriod.Ticks));
        OriginX = originX;
        OriginZ = originZ;
        _waterOffset = new((float)(originX % 32), (float)(originZ % 32));

        static Vector3 Direction(Vector3 value, string name)
        {
            if (!float.IsFinite(value.LengthSquared()) || value.LengthSquared() < 1e-12f)
                throw new ArgumentOutOfRangeException(name);
            return Vector3.Normalize(value);
        }
    }

    /// <summary>Apply to all vertices of a water tile when building or rebasing it. The shader repeats
    /// every 32 metres. Only wrap the origin so interpolation stays continuous across a tile.</summary>
    public Vector2 WaterUv(Vector2 localXZ) => localXZ + _waterOffset;

    /// <summary>Wind and fullStrengthSpeed use the same game-defined units.</summary>
    public Material3D Water(UiColor color, float fullStrengthSpeed) =>
        Material3D.Water(color, WaveStrength(fullStrengthSpeed), WavePhase);

    /// <summary>For a mirror patch drawn in fixed scene coordinates. Its UVs address the reflection image.</summary>
    public Material3D ReflectiveWater(UiColor color, float fullStrengthSpeed, UiTextureId reflection) =>
        Material3D.ReflectiveWater(color, WaveStrength(fullStrengthSpeed), WavePhase, reflection);

    /// <summary>For a displaced water grid in fixed scene coordinates with a separate submerged view.</summary>
    public Material3D RefractiveWater(UiColor color, float fullStrengthSpeed, UiTextureId bed) =>
        Material3D.RefractiveWater(color, WaveStrength(fullStrengthSpeed), WavePhase, bed);

    private float WaveStrength(float fullStrengthSpeed)
    {
        if (!float.IsFinite(fullStrengthSpeed) || fullStrengthSpeed <= 0)
            throw new ArgumentOutOfRangeException(nameof(fullStrengthSpeed));
        return Math.Min(Wind.Length() / fullStrengthSpeed, 1);
    }

    /// <summary>Keep the game's color, atmosphere, grid and intensity. A shadow map can be reused
    /// for several frames without quantizing the sky or the wave phase.</summary>
    public Lighting3D Lighting(in Lighting3D settings, bool moonlight = false) =>
        settings with { ToLight = moonlight ? ToMoon : ToSun };

    public UiShadowMap Shadows(Vector3 focus, float width, float strength = .8f, int resolution = 1024) =>
        new Lighting3D(ToShadowLight, Vector3.One).SunShadows(focus, width, strength, resolution);
}
