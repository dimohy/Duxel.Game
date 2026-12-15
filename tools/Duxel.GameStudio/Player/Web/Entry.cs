using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.JavaScript;
#if DUXEL_PLAYER_VERIFICATION
using System.Text;
using System.Text.Json;
#endif
using Duxel.Browser;
using Duxel.Core;
using Duxel.Game;
using Duxel.Game.Content;

[assembly: System.Runtime.Versioning.SupportedOSPlatform("browser")]

namespace StudioPlayer;

internal static partial class Entry
{
    [UnmanagedCallersOnly(EntryPoint = "duxel_Game_Flush")]
    private static void NativeFlush()
    {
        try { Flush(); }
        catch (Exception error) { BrowserBridge.Report(error); }
    }

#if DUXEL_PLAYER_VERIFICATION
    [UnmanagedCallersOnly(EntryPoint = "duxel_Game_Observe")]
    private static void NativeObserve()
    {
        try { BrowserBridge.ReturnText(Observe()); }
        catch (Exception error) { BrowserBridge.Report(error); }
    }
#endif

    [UnmanagedCallersOnly(EntryPoint = "duxel_Game_Contact")]
    private static int NativeContact(int id, int phase, double x, double y, double milliseconds)
    {
        try { return Contact(id, phase, x, y, milliseconds) ? 1 : 0; }
        catch (Exception error) { BrowserBridge.Report(error); return 0; }
    }

    [UnmanagedCallersOnly(EntryPoint = "duxel_Game_CancelContacts")]
    private static void NativeCancelContacts()
    {
        try { CancelContacts(); }
        catch (Exception error) { BrowserBridge.Report(error); }
    }

    [UnmanagedCallersOnly(EntryPoint = "duxel_Game_DisplayChanged")]
    private static void NativeDisplayChanged(int fullscreen)
    {
        try { DisplayChanged(fullscreen != 0); }
        catch (Exception error) { BrowserBridge.Report(error); }
    }

    private static GameSession? _session;
    private static readonly string Saves = Path.Combine(AppContext.BaseDirectory, "Saves");
    private static readonly Dictionary<string, (long Size, DateTime Time)> Saved = [];

    public static void Main()
    {
        BrowserApp.Initialize();
        using var data = BrowserApp.OpenResource("game.scene");
        var scene = CompiledScene.Decode(data);
        Restore();
        var game = new global::Game
        {
            ReleaseInfo = ReleaseVersion.Length > 0 ? new GameRelease(ReleaseVersion) : null,
            HasGameIcon = HasGameIcon,
            FlushSaves = Flush
        };
        game.Input.Touch.Enable(TouchDevice());
        game.Display.BindBrowser(Fullscreen);
        var session = game.Open(scene, Bindings(), Saves);
        _session = session;
        var screen = game.CreateScreen(session, BrowserApp.RequestFrame, Finished, Controller);
        BrowserApp.Run(new GamePage(screen), relativePointer: game.Input.RightDrag);
    }

    private sealed class GamePage(UiScreen player) : UiScreen, IDisposable
    {
        private double _nextSave;
        public override void Render(UiImmediateContext ui)
        {
            player.Render(ui);
            if (ui.IsPresentationPass && (ui.GetTime() >= _nextSave || _session?.Finished == true))
            {
                Flush();
                _nextSave = ui.GetTime() + .5;
            }
        }

        public void Dispose()
        {
            try { _session?.Dispose(); }
            finally { Flush(); _session = null; }
        }
    }

    // A save is always relative to this project's virtual directory. Storage keys are not paths on the host.
    private static void Restore()
    {
        Directory.CreateDirectory(Saves);
        foreach (var key in SaveNames().Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            if (key.Contains('\\') || key.Split('/').Any(part => part is "" or "." or ".."))
                throw new InvalidDataException("Invalid browser save path.");
            var file = Path.Combine(Saves, key);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllBytes(file, ReadSave(key));
            var info = new FileInfo(file);
            Saved[key] = (info.Length, info.LastWriteTimeUtc);
        }
    }

    internal static void Flush()
    {
        if (_session == null) return;
        var removed = new HashSet<string>(Saved.Keys, StringComparer.Ordinal);
        if (Directory.Exists(Saves))
        {
            foreach (var file in new DirectoryInfo(Saves).EnumerateFiles("*", SearchOption.AllDirectories))
            {
                var key = Path.GetRelativePath(Saves, file.FullName);
                removed.Remove(key);
                var current = (file.Length, file.LastWriteTimeUtc);
                if (Saved.TryGetValue(key, out var last) && last == current) continue;
                WriteSave(key, File.ReadAllBytes(file.FullName));
                Saved[key] = current;
            }
        }
        foreach (var key in removed) { DeleteSave(key); Saved.Remove(key); }
    }

    private static GamepadState Controller()
    {
        int pad = ReadPad();
        if (pad == -1) return default;
        var stick = new Vector2((sbyte)(pad >> 16), (sbyte)(pad >> 24)) / 127f;
        return new(GamepadDevice.FilterStick(stick), (GameButtons)(pad & 0xffff));
    }

#if DUXEL_PLAYER_VERIFICATION
    // Like Studio play tests, only expose the numeric observations volunteered by the game.
    internal static string Observe()
    {
        if (_session?.Simulation is not GameScript game) return "{}";
        var state = new Dictionary<string, double>();
        game.Observe(state);
        using var output = new MemoryStream();
        using (var json = new Utf8JsonWriter(output))
        {
            json.WriteStartObject();
            json.WriteNumber("tick", _session.Clock.Ticks);
            json.WriteString("revision", Revision);
            json.WriteStartObject("state");
            foreach (var pair in state) json.WriteNumber(pair.Key, pair.Value);
            json.WriteEndObject();
            json.WriteEndObject();
        }
        return Encoding.UTF8.GetString(output.GetBuffer(), 0, (int)output.Length);
    }
#endif

    [JSImport("globalThis.duxelPlayer.touchDevice")]
    private static partial bool TouchDevice();

    internal static bool Contact(int id, int phase, double x, double y, double milliseconds)
    {
        if (_session?.Simulation is not GameScript game) return false;
        var touch = game.Input.Touch;
        if (!touch.Enabled && phase == (int)GameTouchPhase.Down) touch.Enable();
        return touch.ContactPoint(id, (GameTouchPhase)phase, new((float)x, (float)y), milliseconds);
    }

    internal static void CancelContacts()
    {
        if (_session?.Simulation is GameScript game) game.Input.Touch.Cancel();
    }

    internal static void DisplayChanged(bool fullscreen)
    {
        if (_session?.Simulation is GameScript game)
        {
            game.Display.BrowserFullscreenChanged(fullscreen);
            BrowserApp.RequestFrame();
        }
    }

    [JSImport("globalThis.duxelPlayer.fullscreen")]
    private static partial void Fullscreen(bool fullscreen);
    [JSImport("globalThis.duxelPlayer.finished")]
    private static partial void Finished();
    [JSImport("globalThis.duxelPlayer.pad")]
    private static partial int ReadPad();
    [JSImport("globalThis.duxelPlayer.names")]
    private static partial string SaveNames();
    [JSImport("globalThis.duxelPlayer.read")]
    private static partial byte[] ReadSave(string key);
    [JSImport("globalThis.duxelPlayer.write")]
    private static partial void WriteSave(string key, byte[] value);
    [JSImport("globalThis.duxelPlayer.remove")]
    private static partial void DeleteSave(string key);
}
