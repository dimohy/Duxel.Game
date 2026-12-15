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
    private static string? Probe { get; set; }

    // The verification template is never copied to a distributable player.
    private static void RunVerification(string[] args)
    {
        Console.OutputEncoding = new System.Text.UTF8Encoding(false);
        try
        {
            if (args is ["--test-update", _] or ["--updated", _, "--test-update", _])
            {
                Probe = Directory.CreateDirectory(Path.GetFullPath(args[^1])).FullName;
                Play(args.Length == 4 ? Guid.ParseExact(args[1], "N") : null, Path.Combine(Probe, "test-saves"));
                return;
            }
            RunScenario(args);
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            Environment.ExitCode = 3;
        }
    }

    private static void RunScenario(string[] args)
    {
        bool control = args is ["--control", _] or ["--control", _, "--graphics"];
        if (!control && args is not (["--test", _, _] or ["--test", _, _, "--capture", _]))
            throw new ArgumentException("Invalid verification command.");
        if (control) Console.SetOut(TextWriter.Null);
        string root = control ? args[1] : Path.GetDirectoryName(Path.GetFullPath(args[2]))!;
        var game = CreateGame();
        using var session = game.Open(LoadScene(), Bindings(), Path.Combine(root, "test-saves"));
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
