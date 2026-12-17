using System.Numerics;
using Duxel.Core;

namespace Duxel.Game.Content;

internal sealed partial class FilmLighting
{
    private readonly UiPixelFilter? _filter;
    private readonly float _width;
    private readonly FilmDenoiser? _denoiser;
    private Vector3[]? _radiance, _albedoSamples, _normalSamples;
    private Vector3[]? _light, _color, _normal;
    private int _stride;
    private bool _composite;

    public bool BeginRadiance(UiOffscreenSurface source, UiColor background)
    {
        if (_filter == null) return false;
        _stride = source.Width;
        _radiance ??= new Vector3[checked(source.Width * source.Height)];
        if (_denoiser != null)
        {
            _normalSamples ??= new Vector3[_radiance.Length];
            _albedoSamples ??= new Vector3[_radiance.Length];
            Array.Clear(_normalSamples);
            Array.Clear(_albedoSamples);
        }
        var sky = UiOffscreenSurface.Unpack(background);
        var difference = Vector3.Abs(Display(_environment) - new Vector3(sky.X, sky.Y, sky.Z));
        _composite = sky.W < 1 || MathF.Max(difference.X, MathF.Max(difference.Y, difference.Z)) > 1.5f / 255;
        if (_composite)
        {
            // A custom backdrop is in display space. Preserve coverage until the final composite.
            source.Clear(default);
            Array.Clear(_radiance);
        }
        else
        {
            source.Clear(background);
            Array.Fill(_radiance, _environment);
        }
        return true;
    }

    public void Resolve(UiOffscreenSurface target, UiOffscreenSurface source, UiColor background)
    {
        if (_denoiser == null)
            target.ResolveRadiance(source, _radiance!, Display, _filter!.Value, _width);
        else
        {
            // OIDN's guide images must have the exact same reconstruction kernel and sampling pattern.
            int size = checked(target.Width * target.Height);
            _light ??= new Vector3[size];
            _color ??= new Vector3[size];
            _normal ??= new Vector3[size];
            target.ResolveLinear(source, _albedoSamples!, _color, _filter!.Value, _width);
            target.ResolveLinear(source, _normalSamples!, _normal, _filter.Value, _width);
            target.ResolveLinear(source, _radiance!, _light, _filter.Value, _width);
            _denoiser.Apply(_light, _color, _normal, target.Width, target.Height);
            var pixels = target.Colors;
            for (int i = 0; i < size; i++)
            {
                uint alpha = pixels[i].Rgba >> 24;
                if (alpha != 0)
                    pixels[i] = UiOffscreenSurface.Pack(new(Display(_light[i]), alpha / 255f));
            }
        }
        if (!_composite) return;
        var bg = UiOffscreenSurface.Unpack(background);
        foreach (ref var pixel in target.Colors)
        {
            if (pixel.Rgba >> 24 == 255) continue;
            if (pixel.Rgba >> 24 == 0) { pixel = background; continue; }
            var fg = UiOffscreenSurface.Unpack(pixel);
            float back = bg.W * (1 - fg.W);
            var mix = (fg * fg.W + bg * back) / (fg.W + back);
            mix.W = fg.W + back;
            pixel = UiOffscreenSurface.Pack(mix);
        }
    }
}
