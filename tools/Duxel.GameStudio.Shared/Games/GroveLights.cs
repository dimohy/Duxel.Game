using System.Numerics;
using Duxel.Core;
using Duxel.Game;

namespace Duxel.GameStudio;

/// <summary>Keep ambient lights on the GPU. Only a beacon pickup appends new seeds.</summary>
internal sealed class GroveLights : IDisposable
{
    private readonly ParticleField2D _field;
    private int _ambient;
    private readonly Vector2 _size;
    private int _lit;
    private double _lastTime;
    private ulong _frame;
    private float _step;
    private readonly UiImmediateContext _ui;

    internal GroveLights(UiImmediateContext ui, Vector2 size, SceneEffects effects)
    {
        _ui = ui;
        _size = size;
        _ambient = effects.ParticleCount;
        _field = new(ui, Seeds(size, _ambient), new(0, 0, size.X, size.Y),
            effects.ParticleSize, effects.ParticleSpeed, sides: 4, maximumSides: 4);
    }

    private static UiGpuParticle[] Seeds(Vector2 size, int count)
    {
        var random = new Random(3217);
        var seeds = new UiGpuParticle[count];
        for (int i = 0; i < seeds.Length; i++)
        {
            var angle = random.NextSingle() * MathF.Tau;
            seeds[i] = new()
            {
                Position = new(20 + random.NextSingle() * (size.X - 40), 20 + random.NextSingle() * (size.Y - 40)),
                Direction = new(MathF.Cos(angle), MathF.Sin(angle)),
                SpeedScale = .25f + random.NextSingle() * .75f,
                SizeScale = .4f + random.NextSingle() * .55f,
                Rotation = angle,
                AngularSpeed = 1.5f,
                Color = (i % 3 == 0 ? new UiColor(165, 255, 192, 188) : new UiColor(255, 240, 132, 213)).Rgba
            };
        }
        return seeds;
    }

    internal void Draw(UiCamera2D camera, double time, int lit, Vector2 origin, double pickupTime, SceneEffects effects)
    {
        if (_frame != _ui.GetDrawDataFrameId())
        {
            _field.SetMotion(effects.ParticleSize, effects.ParticleSpeed);
            if (_ambient != effects.ParticleCount)
            {
                // Keep the live prefix. Only newly added lights receive a seed, and any
                // active pickup burst will be appended after the new ambient range.
                int count = effects.ParticleCount;
                _field.Particles.Truncate(Math.Min(count, _ambient));
                if (count > _ambient) _field.Particles.Append(Seeds(_size, count).AsSpan(_ambient));
                _ambient = count;
                _lit = 0;
            }
            _step = _frame == 0 ? 0 : (float)Math.Max(0, time - _lastTime);
            _frame = _ui.GetDrawDataFrameId();
            _lastTime = time;
            bool active = lit > 0 && time - pickupTime < .55;
            if (_field.Particles.Count > _ambient && (!active || _lit != lit))
                _field.Particles.Truncate(_ambient);
            if (active && _lit != lit) Burst(origin);
            _lit = lit;
        }
        _field.Draw(camera, _step);
    }

    private void Burst(Vector2 origin)
    {
        Span<UiGpuParticle> sparks = stackalloc UiGpuParticle[24];
        for (int i = 0; i < sparks.Length; i++)
        {
            float angle = MathF.Tau * i / sparks.Length;
            sparks[i] = new()
            {
                Position = new(origin.X, origin.Y),
                Direction = new(MathF.Cos(angle), MathF.Sin(angle)),
                SpeedScale = 5 + i % 4 * 1.5f,
                SizeScale = 1.2f + i % 2 * .5f,
                Rotation = angle,
                AngularSpeed = 3,
                Color = (i % 2 == 0 ? new UiColor(255, 205, 55) : new UiColor(255, 255, 203)).Rgba
            };
        }
        _field.Particles.Append(sparks);
    }

    public void Dispose() => _field.Dispose();
}
