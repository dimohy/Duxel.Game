using System.Runtime.CompilerServices;
using Duxel.Game;
using Duxel.Game.Content;

namespace StudioPlayer;

internal static partial class Entry
{
    public static void Main(string[] args)
    {
        if (args.Length != 0 && args is not ["--updated", _])
        {
#if DUXEL_PLAYER_VERIFICATION
            RunVerification(args);
#else
            Environment.ExitCode = 1;
#endif
            return;
        }
        Guid? handoff = args.Length == 0 ? null : Guid.ParseExact(args[1], "N");
        Play(handoff, Path.Combine(GameWindow.LocalDataRoot, "Duxel", "Games", Project));
    }

    private static SceneDocument LoadScene() => CompiledScene.Decode(SceneData);

    private static global::Game CreateGame() => new()
    {
        ReleaseInfo = ReleaseData.IsEmpty ? null : GameRelease.Parse(ReleaseData),
#if DUXEL_MAC_PLAYER
        // Older macOS hosts can open the game but reject the Windows icon
        // before the first frame. Keep the asset for hosts that support it.
        HasGameIcon = HasGameIcon && OperatingSystem.IsMacOS() && Duxel.MacOS.App.MacImageDecoder.Shared.CanDecode("game.ico")
#else
        HasGameIcon = HasGameIcon
#endif
    };

    private static void Play(Guid? handoff, string saves)
    {
        var document = LoadScene();
        var game = CreateGame();
        using var signal = handoff.HasValue && OperatingSystem.IsWindows()
            ? EventWaitHandle.OpenExisting(SignalName(handoff.Value)) : null;
        if (signal != null) game.Ready = () => signal.Set();
        if (handoff == null && game.ReleaseInfo is { Feed: not null } channel &&
            !RuntimeFeature.IsDynamicCodeSupported && OperatingSystem.IsWindows() &&
            System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture == System.Runtime.InteropServices.Architecture.X64 &&
            CheckUpdate(game, channel, saves)) return;
        using var session = game.Open(document, Bindings(), saves);
#if DUXEL_PLAYER_VERIFICATION
        if (Probe != null)
        {
            string frame = Path.Combine(Probe, "launch.png");
            if (File.Exists(frame)) frame = Path.Combine(Probe, $"launch-{Guid.NewGuid():N}.png");
            game.Show(session, frame);
            return;
        }
#endif
        game.Show(session);
    }
}
