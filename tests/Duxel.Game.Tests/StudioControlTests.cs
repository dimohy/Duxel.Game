using Duxel.App;
using Duxel.Core;
using Duxel.Game;
using Duxel.GameStudio;

internal static partial class Program
{
    // Check the final framebuffer, including the platform font, baseline and pixel snapping.
    private static void StudioControlTests(string? directory = null)
    {
        if (directory != null) Directory.CreateDirectory(directory);
        var icon = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Studio.ico"));
        float unscaledHeight = 0;
        Test(1440, 900, 1);
        Test(920, 600, 1.25f);
        Test(640, 480, 1.5f);

        void Test(int width, int height, float scale)
        {
            var capture = new DuxelFrameCapture();
            UiImageData? frame = null;
            using var studio = new StudioScreen
            {
                ScriptedCapture = true,
                AfterFrame = screen =>
                {
                    if (screen.Error != null) throw new InvalidOperationException(screen.Error);
                    if (screen.PresentedFrames > 120) throw new TimeoutException("Studio controls were not captured.");
                    if (screen.PresentedFrames == 10 && !capture.Request(image => frame = image))
                        throw new InvalidOperationException("Could not request the Studio framebuffer.");
                    if (frame != null) DuxelApp.Exit();
                    else DuxelApp.RequestFrame();
                }
            };
            var wrapper = new StudioProbe(studio);
            var options = GameWindow.Options(wrapper, "Studio controls", width, height);
            DuxelApp.Run(options with
            {
                Window = options.Window with { IconData = icon },
                Renderer = options.Renderer with { CollectFrameMetrics = true },
                Font = options.Font with { TextScaleOverride = scale },
                Frame = options.Frame with { Capture = capture }
            });
            if (frame is not { } image) throw new InvalidOperationException("No Studio framebuffer.");
            if (directory != null) DuxelFrameCapture.SavePng(Path.Combine(directory, $"Studio-{width}.png"), image);
            var scene = studio.Viewport;
            // The requested size can differ from the logical client area on a scaled desktop.
            bool panels = scene.X > 0;
            float w = wrapper.Size.X, h = wrapper.Size.Y;
            float sx = image.Width / w, sy = image.Height / h;
            string sample = $"{width}x{height} text {scale:P0}";
            float play = MathF.Round(w * .5f - 82);
            float textHeight = Center("Play", play + 34, 11, 39, 33, dark: true);
            if (scale == 1) unscaledHeight = textHeight;
            else Check(textHeight > unscaledHeight, $"{sample} grows the text from {unscaledHeight:F1} to {textHeight:F1}");
            if (w >= 420) Center("Save", w - 85, 11, 39, 33);
            if (!panels)
            {
                Check(scene is { X: 0, Y: 96 } && scene.Width == w, sample + " keeps a usable compact viewport");
                return;
            }
            var x = scene.X + scene.Width + 14;
            float diagnostics = h - 29 - Math.Clamp(MathF.Floor((h - 85) * .265f), 162, 211);
            Center("Inspector", x + 3, 63, 70, 27);
            Center("Effects", x + 81, 63, 64, 27);
            Center("Profiler", x + 3, diagnostics + 7, 70, 27);
            Center("Console", x + 81, diagnostics + 7, 64, 27);
            Center("Add key", scene.X + 145, scene.Y + scene.Height + 9, 69, 27);

            float Center(string caption, float left, float top, float span, float height, bool dark = false)
            {
                int first = image.Height, last = -1;
                for (int y = (int)MathF.Ceiling(top * sy) + 1; y < (int)((top + height) * sy) - 1; y++)
                for (int x = (int)MathF.Ceiling(left * sx); x < (int)((left + span) * sx); x++)
                {
                    var green = image.RgbaPixels[(y * image.Width + x) * 4 + 1];
                    if (dark ? green > 140 : green < 117) continue;
                    first = Math.Min(first, y);
                    last = y;
                    break;
                }
                float offset = (first + last + 1) * .5f - (top + height * .5f) * sy;
                Check(last - first >= 5 * sy && Math.Abs(offset) <= 1.01f,
                    $"{sample} {caption} ink center offset {offset:F2} px ({first}..{last})");
                return (last - first + 1) / sy;
            }
        }
    }

    private sealed class StudioProbe(StudioScreen studio) : UiScreen
    {
        public UiVector2 Size { get; private set; }
        public override void Render(UiImmediateContext ui)
        {
            Size = ui.GetMainViewport().Size;
            studio.Render(ui);
        }
    }
}
