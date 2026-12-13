using System.Globalization;
using Duxel.Core;
using Duxel.Game;

namespace Duxel.GameStudio;

public sealed partial class StudioScreen
{
    private int _effectsScroll;
    private string? _effectDrag;

    private void EffectsPanel(UiRect body)
    {
        var editor = EffectsEditor;
        var fx = editor.Document.Effects;
        bool spatial = editor.Document.Template == "Windpost";
        bool particles = editor.Document.Template == "Grove";
        const int row = 34;
        float height = (spatial ? 14 : particles ? 8 : 4) * row + 30;
        if (_effectDrag == null && Over(body)) _effectsScroll -= (int)(_ui.GetMouseWheel() * row);
        _effectsScroll = Math.Clamp(_effectsScroll, 0, (int)Math.Max(0, height - body.Height));
        float x = body.X + 16, y = body.Y - _effectsScroll, w = body.Width - 32;
        if (Playing)
        {
            Label(new(x, y, w - 64, 28), "Play preview", Gold, 13);
            if (Button(new(x + w - 62, y, 62, 27), "Apply", enabled: fx != Editor.Document.Effects, accent: Mint))
            {
                Editor.SetEffects(fx);
                Report("Applied play settings to the scene");
            }
        }
        else
        {
            Label(new(x, y, w - 66, 28), "Scene settings", Text, 13);
            if (Button(new(x + w - 60, y, 60, 27), "Reset", enabled: fx != SceneEffects.Default))
                editor.SetEffects(SceneEffects.Default);
        }
        y += row;

        if (spatial)
        {
            Section("Lighting", null);
            Slider("Sun angle", fx.SunAngle, -180, 180, 1, static (s, v) => s with { SunAngle = v });
            Slider("Sunlight", fx.SunIntensity, 0, 2, .01f, static (s, v) => s with { SunIntensity = v });
            Slider("Ambient", fx.Ambient, 0, 1, .01f, static (s, v) => s with { Ambient = v });
            Slider("Point light", fx.PointIntensity, 0, 3, .01f, static (s, v) => s with { PointIntensity = v });

            if (Section("Sun shadows", fx.Shadows)) editor.SetEffects(fx with { Shadows = !fx.Shadows });
            Slider("Strength", fx.ShadowStrength, 0, 1, .01f, static (s, v) => s with { ShadowStrength = v }, fx.Shadows);
            Label(new(x, y, 74, 29), "Map size", fx.Shadows ? Muted : Dim, 13);
            float part = (w - 76) * .25f;
            for (int i = 0; i < 4; ++i)
            {
                int resolution = 256 << i;
                if (Button(new(x + 76 + part * i, y + 2, part - 3, 25), resolution.ToString(CultureInfo.InvariantCulture),
                    selected: resolution == fx.ShadowResolution, enabled: fx.Shadows))
                    editor.SetEffects(fx with { ShadowResolution = resolution });
            }
            y += row;

            if (Section("Post-processing", fx.PostProcessing)) editor.SetEffects(fx with { PostProcessing = !fx.PostProcessing });
            Slider("Exposure", fx.Post.Exposure, -4, 4, .01f,
                static (s, v) => s with { Post = s.Post with { Exposure = v } }, fx.PostProcessing);
            Slider("Saturation", fx.Post.Saturation, -1, 1, .01f,
                static (s, v) => s with { Post = s.Post with { Saturation = v } }, fx.PostProcessing);
            Slider("Vignette", fx.Post.Vignette, 0, 1, .01f,
                static (s, v) => s with { Post = s.Post with { Vignette = v } }, fx.PostProcessing);
            Slider("Glow", fx.Post.Glow, 0, 1, .01f,
                static (s, v) => s with { Post = s.Post with { Glow = v } }, fx.PostProcessing);
        }
        else
        {
            Section("Atmosphere", null);
            Slider("Night", fx.Night, 0, 1, .01f, static (s, v) => s with { Night = v });
            Slider("Vignette", fx.EdgeShade, 0, 1, .01f, static (s, v) => s with { EdgeShade = v });
            if (particles)
            {
                if (Section("GPU fireflies", fx.Particles)) editor.SetEffects(fx with { Particles = !fx.Particles });
                Slider("Count", fx.ParticleCount, 0, SceneEffects.MaximumParticles, 1,
                    static (s, v) => s with { ParticleCount = (int)v }, fx.Particles);
                Slider("Radius", fx.ParticleSize, .5f, 6, .05f,
                    static (s, v) => s with { ParticleSize = v }, fx.Particles);
                Slider("Speed", fx.ParticleSpeed, 0, 60, .5f,
                    static (s, v) => s with { ParticleSpeed = v }, fx.Particles);
            }
        }
        Label(new(x, y, w, 24), Playing ? "Stop discards unapplied changes." : "Drag a slider or click a value.", Muted, 12);
        if (height > body.Height)
            Box(new(body.X + body.Width - 6, body.Y + _effectsScroll * body.Height / height, 3, body.Height * body.Height / height), Edge, 1);
        if (_effectDrag != null && !_down) EndDrag();

        bool Section(string title, bool? on)
        {
            Line(x, y, x + w, y, Edge);
            Label(new(x, y, w - 44, row), title, Text, 14);
            y += row;
            if (on is not bool enabled) return false;
            var track = new UiRect(x + w - 37, y - 26, 36, 18);
            var toggle = Interact(new(track.X - 4, track.Y - 5, 44, 28), title);
            bool hot = toggle.Hovered || toggle.Held;
            Box(track, enabled ? new UiColor(41, 137, 119) : hot ? Hover : Edge, 9);
            Dot(track.X + (enabled ? 27 : 9), track.Y + 9, 6, enabled || hot ? Text : Muted);
            FocusRing(track, toggle);
            return toggle.Activated;
        }

        void Slider(string title, float value, float min, float max, float step,
            Func<SceneEffects, float, SceneEffects> change, bool enabled = true)
        {
            var track = new UiRect(x + 80, y, w - 137, 28);
            var field = new UiRect(x + w - 46, y, 46, 27);
            bool hot = enabled && Hot(track, UiMouseCursor.ResizeEW);
            var numeric = Interact(field, title, enabled, cursor: UiMouseCursor.TextInput);
            if (hot && _click)
            {
                editor.BeginGesture();
                _effectDrag = title;
            }
            if (_effectDrag == title && (_down || _ui.IsMouseReleased(0)))
            {
                float ratio = Math.Clamp((_mouse.X - track.X) / track.Width, 0, 1);
                float raw = min + (max - min) * ratio;
                var result = Math.Clamp(MathF.Round(raw / step) * step, min, max);
                result = MathF.Round(result, 3);
                if (value != result)
                {
                    editor.SetEffects(change(fx, result));
                    value = result;
                }
            }
            if (numeric.Activated)
                EditEffect(title, value, min, max, step == 1, change);

            Label(new(x, y, 76, 28), title, enabled ? Muted : Dim, 13);
            float knob = track.X + track.Width * ((value - min) / (max - min));
            var color = !enabled ? Dim : hot || _effectDrag == title ? Mint : Blue;
            Box(new(track.X, y + 12, track.Width, 4), Edge, 2);
            Box(new(track.X, y + 12, knob - track.X, 4), color, 2);
            Dot(knob, y + 14, hot || _effectDrag == title ? 6 : 5, color);
            FrameControl(field, numeric, enabled: enabled, field: true);
            Label(field, value.ToString("0.##", CultureInfo.InvariantCulture), enabled ? Text : Dim, 12, UiItemHorizontalAlign.Center);
            y += row;
        }
    }

    private void EditEffect(string title, float value, float min, float max, bool integer,
        Func<SceneEffects, float, SceneEffects> change)
    {
        var editor = EffectsEditor;
        string hint = FormattableString.Invariant($"Enter a value from {min} to {max}.");
        Prompt(title, hint, value.ToString("R", CultureInfo.InvariantCulture), text =>
        {
            if (!float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var result)
                || !float.IsFinite(result) || result < min || result > max || integer && !float.IsInteger(result))
                throw new FormatException(integer ? "Enter a whole number in range." : "Value out of range.");
            editor.SetEffects(change(editor.Document.Effects, result));
        });
    }
}
