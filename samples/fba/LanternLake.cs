#:property TargetFramework=net11.0
#:property OutputType=WinExe
#:property PublishAot=false
#:property SelfContained=false
#:package Duxel.Game@0.7.5
#:package Duxel.Windows.App@0.7.17
#:package Duxel.Linux.App@0.7.17

using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using Duxel.App;
using Duxel.Core;
using Duxel.Game;

using var lake = new LanternLake();
DuxelApp.Run(GameWindow.Options(lake, "Lantern Lake", 1280, 720));

/// <summary>Every pixel of the lake comes from one C# loop. Press Space to run the same loop on the CPU.</summary>
sealed class LanternLake : UiScreen, IDisposable
{
    private const int Width = 1280, Height = 720;
    private const float Horizon = .55f;
    private readonly GpuArray<UiColor> _picture = new(Width * Height);
    private readonly Vector3[] _lanterns = new Vector3[42];
    // The window may still read the pictures of the last frames.
    private readonly byte[][] _pixels = [new byte[Width * Height * 4], new byte[Width * Height * 4], new byte[Width * Height * 4], new byte[Width * Height * 4]];
    private readonly Stopwatch _drawing = new(), _clock = Stopwatch.StartNew();
    private TimeSpan _cpu = Environment.CpuUsage.TotalTime;
    private UiTextureId _texture;
    private string _reading = "";
    private int _frame, _frames;

    public override void Render(UiImmediateContext ui)
    {
        if (ui.IsKeyPressed(UiKey.Space, repeat: false))
        {
            Gpu.Mode = Gpu.Mode == GpuMode.Cpu ? GpuMode.Automatic : GpuMode.Cpu;
            Measure();
            _reading = "";
        }
        if (!ui.IsPresentationPass) return;
        var pixels = _pixels[_frame++ % _pixels.Length];
        _drawing.Start();
        Draw((float)ui.GetTime());
        _picture.CopyTo(MemoryMarshal.Cast<byte, UiColor>(pixels));
        _drawing.Stop();
        _frames++;
        if (_clock.Elapsed.TotalSeconds > 1) Measure();

        bool first = _texture == default;
        if (first) _texture = ui.AllocateOwnedTextureId();
        ui.QueueTextureUpdate(new(first ? UiTextureUpdateKind.Create : UiTextureUpdateKind.Update, _texture,
            UiTextureFormat.Rgba8Unorm, Width, Height, pixels, 0, 0, Width, Height) { IsColorImage = true });
        var size = ui.GetMainViewport().Size;
        float scale = MathF.Max(size.X / Width, size.Y / Height);
        var edge = new UiVector2(.5f - size.X / scale / Width / 2, .5f - size.Y / scale / Height / 2);
        ui.GetWindowDrawList().AddImage(_texture, new(0, 0), new(size.X, size.Y), edge, new(1 - edge.X, 1 - edge.Y), new(255, 255, 255));
        ui.SetCursorScreenPos(new(20, 16));
        ui.TextColored(new(231, 240, 255), Gpu.IsAvailable ? Gpu.Adapter : "CPU");
        ui.SetCursorScreenPos(new(20, 40));
        ui.TextColored(new(255, 205, 130), _reading.Length > 0 ? _reading : "Measuring…");
        ui.SetCursorScreenPos(new(20, 64));
        ui.TextColored(new(150, 164, 200), Gpu.IsAvailable ? "Space: run the same loop on the CPU" : "Space: run the same loop on the graphics adapter");
        ui.RequestFrameAt(ui.GetTime());
    }

    private void Measure()
    {
        var cpu = Environment.CpuUsage.TotalTime;
        double cores = (cpu - _cpu) / _clock.Elapsed;
        if (_frames > 0)
            _reading = $"{_drawing.Elapsed.TotalMilliseconds / _frames:F1} ms per picture   {_frames / _clock.Elapsed.TotalSeconds:F0} pictures per second   {cores / Environment.ProcessorCount:P0} of the CPU";
        (_cpu, _frames) = (cpu, 0);
        _drawing.Reset();
        _clock.Restart();
    }

    private void Draw(float time)
    {
        for (int i = 0; i < _lanterns.Length; i++)
        {
            float depth = (i * .618034f) % 1, drift = i * 2.4f + time * (.006f + .01f * depth);
            _lanterns[i] = new(MathF.Sin(drift) * 1.05f, Horizon - .035f - .42f * depth * depth - .012f * MathF.Sin(time * .7f + i), .006f + .02f * ((i * .381966f) % 1));
        }
        Gpu.For(Width, Height, (x, y) =>
        {
            var p = new Vector2(x + .5f - Width * .5f, y + .5f) / Height;
            Vector3 light;
            if (p.Y < Horizon) light = Above(p, time, 0);
            else
            {
                // Each point of the water mirrors several places, spread by the waves.
                float near = p.Y - Horizon, far = .035f / (near + .006f);
                light = default;
                for (int i = 0; i < 6; i++)
                {
                    float wave = MathF.Sin(p.X * far * 60 + far * 34 + time * 1.3f + i * 1.9f) + MathF.Sin(p.X * far * -37 + far * 71 - time * 1.7f + i * 2.7f);
                    light += Above(new(p.X + wave * near * .02f, 2 * Horizon - p.Y - near * .16f * (wave + i * .5f)), time, .002f + .11f * near);
                }
                light = light * (.11f + .03f * MathF.Exp(-9 * near)) + new Vector3(.004f, .008f, .02f);
            }
            _picture[y * Width + x] = UiOffscreenSurface.Pack(new(Vector3.SquareRoot(Vector3.One - new Vector3(MathF.Exp(-light.X), MathF.Exp(-light.Y), MathF.Exp(-light.Z))), 1));
        });
    }

    /// <summary>The light above the water: sky, stars, moon, hills and lanterns. The water blurs what it mirrors and shows no stars.</summary>
    private Vector3 Above(Vector2 p, float time, float blur)
    {
        float high = Math.Clamp((Horizon - p.Y) / Horizon, 0, 1);
        var light = Vector3.Lerp(new(.055f, .032f, .075f), new(.004f, .006f, .022f), MathF.Sqrt(high));
        var cell = new Vector2(MathF.Floor(p.X * 46), MathF.Floor(p.Y * 46));
        float chance = Noise(cell);
        if (blur == 0 && chance > .9f)
        {
            var star = (cell + new Vector2(.2f + .6f * Noise(cell + new Vector2(7, 3)), .2f + .6f * Noise(cell + new Vector2(1, 9)))) / 46;
            light += new Vector3(.7f, .78f, 1) * (MathF.Exp(-1100 * Vector2.Distance(p, star)) * (1.2f + MathF.Sin(time * 2 + chance * 900)));
        }
        float moon = Vector2.Distance(p, new(.52f, .16f));
        light += new Vector3(1.5f, 1.45f, 1.2f) * Step(.045f - moon, .002f + blur) + new Vector3(.05f, .06f, .1f) * MathF.Exp(-6 * moon);
        float back = .075f + .03f * MathF.Sin(p.X * 3.1f + 1) + .012f * MathF.Sin(p.X * 11 + 2);
        float front = .03f + .02f * MathF.Sin(p.X * 4.7f + 4) + .006f * MathF.Sin(p.X * 23);
        light = Vector3.Lerp(light, new(.012f, .012f, .034f), Step(p.Y - Horizon + back, .002f));
        light = Vector3.Lerp(light, new(.004f, .005f, .014f), Step(p.Y - Horizon + front, .002f));
        foreach (var lantern in _lanterns)
        {
            float d = Vector2.Distance(p, new(lantern.X, lantern.Y)) / lantern.Z;
            light += new Vector3(1, .42f, .1f) * (1.6f * MathF.Exp(-d * d) + .035f * MathF.Exp(-.35f * d));
        }
        return light;
    }

    private static float Step(float value, float width) => Math.Clamp(value / width + .5f, 0, 1);

    private static float Noise(Vector2 cell)
    {
        float value = MathF.Sin(Vector2.Dot(cell, new(12.9898f, 78.233f))) * 437.585f;
        return value - MathF.Floor(value);
    }

    public void Dispose() => _picture.Dispose();
}
