using Duxel.App;
using Duxel.Core;

namespace Duxel.Game;

/// <summary>FullWindow fills the desktop work area. Fullscreen occupies the monitor at its existing resolution.</summary>
public enum GameWindowMode { Windowed, FullWindow, Fullscreen }

/// <summary>Per-window display settings. GameScript binds this automatically.
/// For a custom UiScreen, pass the result of Bind to DuxelApp.Run and call Apply in Render.</summary>
public sealed partial class GameDisplay
{
    private nint _window;
    private Action<bool>? _browserFullscreen;
    private bool _fullscreenPending;
    private GameWindowMode _requested;
    private bool _vsync = true, _syncChanged, _rateChanged;
    private int _targetFrameRate;
    public bool CollectFrameMetrics { get; set; }
    public GameWindowMode AppliedMode { get; private set; }
    public bool Attached => _window != 0 || _browserFullscreen != null;
    public GameWindowMode Mode
    {
        get => _requested;
        set => _requested = Enum.IsDefined(value) ? value : throw new ArgumentOutOfRangeException(nameof(value));
    }
    public bool VSync
    {
        get => _vsync;
        set { _vsync = value; _syncChanged = true; }
    }

    /// <inheritdoc cref="UiState.TargetFrameRate"/>
    public int TargetFrameRate
    {
        get => _targetFrameRate;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _targetFrameRate = value;
            _rateChanged = true;
        }
    }

    /// <summary>The web player fills the tab. Its only other mode is browser fullscreen.</summary>
    public void BindBrowser(Action<bool> requestFullscreen)
    {
        ArgumentNullException.ThrowIfNull(requestFullscreen);
        _browserFullscreen = requestFullscreen;
    }

    /// <summary>Report the browser's decision, including permission refusal or an exit with Escape.</summary>
    public void BrowserFullscreenChanged(bool fullscreen)
    {
        if (_browserFullscreen == null) throw new InvalidOperationException("Bind the browser display first.");
        _fullscreenPending = false;
        AppliedMode = Mode = fullscreen ? GameWindowMode.Fullscreen : GameWindowMode.Windowed;
    }

    public void CycleMode() => Mode = Mode switch
    {
        GameWindowMode.Windowed when _browserFullscreen != null => GameWindowMode.Fullscreen,
        GameWindowMode.Windowed => GameWindowMode.FullWindow,
        GameWindowMode.FullWindow => GameWindowMode.Fullscreen,
        _ => GameWindowMode.Windowed
    };

    public DuxelAppOptions Bind(DuxelAppOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var window = options.Window;
        if (!_syncChanged) _vsync = window.VSync;
        if (!_rateChanged) _targetFrameRate = window.TargetFrameRate;
        return options with
        {
            Window = window with
            {
                VSync = VSync,
                TargetFrameRate = TargetFrameRate,
                WindowCreated = handle =>
                {
                    _window = handle;
                    AppliedMode = GameWindowMode.Windowed;
                    if (OperatingSystem.IsMacOS()) _mac = new MacWindow(handle);
                    window.WindowCreated?.Invoke(handle);
                }
            },
            Renderer = options.Renderer with { CollectFrameMetrics = CollectFrameMetrics || options.Renderer.CollectFrameMetrics }
        };
    }

    /// <summary>Apply pending changes on the window thread. No global state or display resolution changes.</summary>
    public void Apply(UiImmediateContext ui)
    {
        ArgumentNullException.ThrowIfNull(ui);
        if (!ui.IsPresentationPass) return;
        if (_syncChanged)
        {
            ui.SetVSync(VSync);
            _syncChanged = false;
        }
        if (_rateChanged)
        {
            ui.SetTargetFrameRate(TargetFrameRate);
            _rateChanged = false;
        }
        if (!Attached) return;
        if (_mac != null)
        {
            AppliedMode = _mac.Apply(Mode);
            return;
        }
        if (AppliedMode == Mode) return;
        if (_browserFullscreen != null)
        {
            if (_fullscreenPending) return;
            if (Mode == GameWindowMode.FullWindow) Mode = GameWindowMode.Windowed;
            if (AppliedMode != Mode)
            {
                _fullscreenPending = true;
                _browserFullscreen(Mode == GameWindowMode.Fullscreen);
            }
            return;
        }
        if (OperatingSystem.IsWindows()) ApplyWindows();
        else if (OperatingSystem.IsLinux()) ApplyX11();
        else throw new PlatformNotSupportedException("Window modes require a Windows, X11 or macOS desktop.");
        AppliedMode = Mode;
        DuxelApp.RequestFrame();
    }
}
