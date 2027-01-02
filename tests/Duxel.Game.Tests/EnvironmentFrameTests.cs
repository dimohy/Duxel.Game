using System.Numerics;
using Duxel.Core;
using Duxel.Game;

internal static partial class Program
{
    private static void EnvironmentFrameTests()
    {
        static EnvironmentFrame3D Sample(long ticks, double x = 0, double z = 0) =>
            new(new(2, 1, 0), new(-1, 2, 0), Vector3.UnitY, new(3, 4),
                TimeSpan.FromTicks(ticks), TimeSpan.FromSeconds(8), x, z);

        var initial = Sample(0);
        var light = Lighting3D.Daylight with { ShadowMap = initial.Shadows(Vector3.Zero, 12) };
        var color = new UiColor(34, 103, 161, 128);
        var expected = new List<Material3D>();
        foreach (int rate in new[] { 30, 60, 120 })
        {
            bool same = true;
            for (int i = 0; i <= rate * 10; i++)
            {
                var frame = Sample((long)i * TimeSpan.TicksPerSecond / rate);
                var surface = frame.Water(color, 10);
                same &= surface.Roughness == .5f && surface.Metallic == frame.WavePhase &&
                        frame.Lighting(light).ShadowMap.Equals(light.ShadowMap);
                if (rate == 30) expected.Add(surface);
                else if (i % (rate / 30) == 0) same &= surface == expected[i / (rate / 30)];
            }
            Check(same, $"Environment holds the same water phase at {rate} Hz with a cached shadow map");
        }
        var sun = initial.Lighting(light);
        var moon = initial.Lighting(light, moonlight: true);
        Check(sun.ToLight == initial.ToSun && moon.ToLight == initial.ToMoon && sun.ToLight != initial.ToShadowLight &&
              light.ShadowMap.Equals(new Lighting3D(initial.ToShadowLight, Vector3.One).SunShadows(Vector3.Zero, 12)),
            "Sun and moon reflections use sky directions independent of the terrain shadow");
        Check(initial.Water(color, 1).Roughness == 1 && Sample(-TimeSpan.TicksPerSecond).WavePhase == .875f,
            "Wind strength saturates and times before the shared epoch wrap");
        const long elapsed = 7_200_000_012_345_678;
        var paused = Sample(elapsed);
        var mirror = paused.ReflectiveWater(color, 10, new UiTextureId(271));
        bool supports = Enum.GetName((UiMeshShader)5) == "ReflectiveWater";
        Check(supports == Material3D.SupportsReflectiveWater && mirror.Texture.Value == (supports ? 271u : 0u) &&
            mirror.Shader.ToString() == (supports ? "ReflectiveWater" : "Shadow") && mirror.AlphaCutoff == 0 &&
            mirror.Metallic == paused.WavePhase && mirror.Roughness == .5f && mirror.Color == paused.Water(color, 10).Color,
            $"A reflection patch uses the environment's time and wind or the still fallback ({mirror.Shader})");
        if (supports) Throws<ArgumentException>(() => paused.ReflectiveWater(color, 10, default),
            "A reflection needs a texture on this renderer");
        Check(paused.Water(color, 10) == Sample(elapsed).Water(color, 10) &&
              paused.WavePhase == Sample(elapsed % (8 * TimeSpan.TicksPerSecond)).WavePhase,
            "Pause, reconnect and long travel retain fractional wave time");
        var a = Sample(elapsed, 1_000_000_031.25, -1_000_000_031.25);
        var b = Sample(elapsed, 1_000_000_040.25, -1_000_000_024.25);
        var uv = a.WaterUv(new(8, 6));
        var rebased = b.WaterUv(new(-1, -1));
        Check((uv.X - rebased.X) % 32 == 0 && (uv.Y - rebased.Y) % 32 == 0 &&
            a.WaterUv(Vector2.UnitX) - a.WaterUv(Vector2.Zero) == Vector2.UnitX &&
            a.Water(color, 10) == b.Water(color, 10), "A billion-metre origin shift preserves the repeating pattern and interpolation");
        Throws<ArgumentOutOfRangeException>(() => initial.Water(color, 0), "Reject an undefined wind scale");
        Throws<ArgumentOutOfRangeException>(() => Sample(0, double.NaN), "Reject non-finite regional origins");
        Throws<ArgumentOutOfRangeException>(() => new EnvironmentFrame3D(default, default, default, default,
            TimeSpan.Zero, TimeSpan.FromSeconds(2), 0, 0), "Reject invalid sky directions");
    }
}
