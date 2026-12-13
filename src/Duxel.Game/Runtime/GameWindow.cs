using Duxel.App;
using Duxel.Core;

namespace Duxel.Game;

/// <summary>Desktop defaults for DuxelApp.Run. Reference the matching platform host in the application.</summary>
public static class GameWindow
{
    public static DuxelAppOptions Options(UiScreen screen, string title, int width = 1280, int height = 720,
        DuxelFontOptions? font = null)
    {
        ArgumentNullException.ThrowIfNull(screen);
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        return new()
        {
            Screen = screen,
            Window = new() { Title = title, Width = width, Height = height, VSync = true },
            Renderer = new() { MsaaSamples = 4 },
            Frame = new() { UseEventDrivenPlatformLoop = true },
            Font = font ?? DesktopFont()
        };
    }

    private static DuxelFontOptions DesktopFont()
    {
        var font = new DuxelFontOptions { FastStartup = false, FontSize = 16 };
        if (!OperatingSystem.IsLinux()) return font;
        const string dejavu = "/usr/share/fonts/truetype/dejavu/DejaVuSans";
        const string regular = dejavu + ".ttf", bold = dejavu + "-Bold.ttf";
        const string nanum = "/usr/share/fonts/truetype/nanum/NanumGothic.ttf";
        string secondary = File.Exists(nanum) ? nanum : regular;
        return font with
        {
            PrimaryFontPath = regular, SecondaryFontPath = secondary,
            Typography = new(regular, bold, bold, secondary, secondary, secondary) { Monospace = dejavu + "Mono.ttf" }
        };
    }
}
