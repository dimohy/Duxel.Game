using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Duxel.Game;
using Duxel.Game.Content;

namespace StudioPlayer;

internal sealed record TestReport(string Revision, bool DynamicCode, GamePlayResult Result);

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(GameStep[]))]
[JsonSerializable(typeof(TestReport))]
[JsonSerializable(typeof(GameUpdateResult))]
[JsonSerializable(typeof(PlayRequest))]
[JsonSerializable(typeof(PlayResponse))]
internal partial class Protocol : JsonSerializerContext;

internal static partial class Entry
{
    public static void Main(string[] args)
    {
        bool testing = args is ["--test", _, _] or ["--test", _, _, "--capture", _];
        testing |= args is ["--control", _] or ["--control", _, "--graphics"];
        bool startup = args is ["--test-update", _] or ["--updated", _] or ["--updated", _, "--test-update", _];
        if (args.Length != 0 && !testing && !startup)
            throw new ArgumentException("Run without arguments to play, or use --test steps.json result.json [--capture frame.png].");
        if (!testing && !startup) { Run(args, false); return; }

        // Report script errors over the same UTF-8 pipe as the compiler. Unhandled exceptions in
        // a desktop process can otherwise open a platform crash dialog during an unattended test.
        if (testing) Console.OutputEncoding = new System.Text.UTF8Encoding(false);
        try { Run(args, testing); }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            Environment.ExitCode = 3;
        }
    }

    private static void Run(string[] args, bool testing)
    {
        using var stream = typeof(Entry).Assembly.GetManifestResourceStream("game.scene")
            ?? throw new InvalidDataException("The compiled scene is missing.");
        var document = CompiledScene.Decode(stream);
        // A test must never read or overwrite the player's progress.
        bool control = testing && args[0] == "--control";
        if (control) Console.SetOut(TextWriter.Null); // Reserve the protocol pipe before running user code.
        Guid? handoff = args is ["--updated", var id, ..] ? Guid.ParseExact(id, "N") : null;
        string? probe = !testing && args.Length >= 2 && args[^2] == "--test-update"
            ? Directory.CreateDirectory(Path.GetFullPath(args[^1])).FullName : null;
        string saves = probe != null ? Path.Combine(probe, "test-saves")
            : control ? Path.Combine(args[1], "test-saves")
            : testing ? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(args[2]))!, "test-saves")
            : Path.Combine(GameWindow.LocalDataRoot, "Duxel", "Games", Project);
        var game = new global::Game
        {
            ReleaseInfo = ReleaseData.Length == 0 ? null : GameRelease.Parse(Convert.FromBase64String(ReleaseData)),
            HasGameIcon = HasGameIcon
        };
        using var signal = handoff.HasValue && OperatingSystem.IsWindows()
            ? EventWaitHandle.OpenExisting(SignalName(handoff.Value)) : null;
        if (signal != null) game.Ready = () => signal.Set();
        if (!testing && handoff == null && game.ReleaseInfo is { Feed: not null } channel &&
            !RuntimeFeature.IsDynamicCodeSupported && OperatingSystem.IsWindows() &&
            System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture == System.Runtime.InteropServices.Architecture.X64 &&
            CheckUpdate(game, channel, saves, probe)) return;
        using var session = game.Open(document, Bindings(), saves);
        if (!testing)
        {
            // An update probe reuses its save directory across versions. Preserve earlier frames.
            string? frame = probe == null ? null : Path.Combine(probe, "launch.png");
            if (frame != null && File.Exists(frame)) frame = Path.Combine(probe!, $"launch-{Guid.NewGuid():N}.png");
            game.Show(session, frame);
            return;
        }

        if (control)
        {
            new Control(game, session, args[1], Revision).Run(args.Length == 3);
            return;
        }
        var steps = JsonSerializer.Deserialize(File.ReadAllBytes(args[1]), Protocol.Default.GameStepArray)
            ?? throw new InvalidDataException("Missing test inputs.");
        var result = GamePlayTest.Run(session, steps);
        if (args.Length == 5) game.Show(session, args[4]);
        var report = new TestReport(Revision, RuntimeFeature.IsDynamicCodeSupported, result);
        File.WriteAllBytes(args[2], JsonSerializer.SerializeToUtf8Bytes(report, Protocol.Default.TestReport));
        Environment.ExitCode = result.Passed ? 0 : 2;
    }
}
