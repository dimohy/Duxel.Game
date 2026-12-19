using System.Text.Json;

namespace Duxel.Game;

/// <summary>Voice sends Opus. Text and Draft are local only. Draft results have
/// a separate reader and can wait for a slow first model download.</summary>
public enum GameVoiceMode { Voice, Text, Draft }
public enum GameSpeechLanguage { Korean, English }
public enum GameSpeechState { Off, Loading, Ready, Transcribing, Sleeping, Failed }

/// <summary>Optional local speech provider. The model never owns the recording device or the game connection.</summary>
public interface IGameSpeechModel : IAsyncDisposable
{
    string Backend { get; }
    Task<string> RecognizeAsync(ReadOnlyMemory<short> samples, CancellationToken token);
}

public delegate Task<IGameSpeechModel> GameSpeechLoader(GameSpeechLanguage language, CancellationToken token);
public sealed record GameSpeechWord(string Term, string[] Aliases, bool Phonetic);

/// <summary>Opt-in Studio settings. A game with only voice.json never ships a speech backend.</summary>
public sealed record GameSpeechSettings(Uri Desktop, string Web, TimeSpan Idle, TimeSpan MobileIdle, GameSpeechWord[] Words)
{
    public const string Asset = "Assets/speech.json";

    public static GameSpeechSettings Parse(ReadOnlyMemory<byte> data)
    {
        if (data.Span.StartsWith("\uFEFF"u8)) data = data[3..];
        if (data.Length > 16 * 1024 * 1024) throw new InvalidDataException("speech.json exceeds 16 MiB.");
        try
        {
            using var document = JsonDocument.Parse(data);
            var root = document.RootElement;
            if (root.EnumerateObject().Count() != 5 ||
                !Uri.TryCreate(root.GetProperty("desktop").GetString(), UriKind.Absolute, out var desktop) ||
                (desktop.Scheme != "https" && !(desktop.Scheme == "http" && desktop.IsLoopback)) ||
                desktop.UserInfo.Length != 0 || desktop.Query.Length != 0 || desktop.Fragment.Length != 0 ||
                !desktop.AbsolutePath.EndsWith('/') || root.GetProperty("web").GetString() is not { } web ||
                web.Length < 2 || !web.EndsWith('/') || web.StartsWith('/') || web.Contains("//", StringComparison.Ordinal) ||
                web.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_' or '/')))
                throw new InvalidDataException("Use an HTTPS model folder and a relative same-origin web folder.");
            int idle = root.GetProperty("idleSeconds").GetInt32();
            int mobile = root.GetProperty("mobileIdleSeconds").GetInt32();
            if (idle is < 1 or > 3600 || mobile < 1 || mobile > idle)
                throw new InvalidDataException("Use 1 to 3600 idle seconds and a mobile timeout no longer than desktop.");
            List<GameSpeechWord> words = [];
            HashSet<string> spellings = new(StringComparer.Ordinal);
            string ReadWord(JsonElement item)
            {
                string? text = item.GetString();
                if (string.IsNullOrEmpty(text) || text.Length > 64 || !text.All(c => char.IsLetterOrDigit(c) || c == '_') ||
                    !spellings.Add(text)) throw new InvalidDataException("Expected a unique word of 1 to 64 letters or digits.");
                return text;
            }
            foreach (var entry in root.GetProperty("words").EnumerateArray())
            {
                string term = ReadWord(entry.GetProperty("term"));
                string[] aliases = entry.GetProperty("aliases").EnumerateArray().Select(ReadWord).ToArray();
                bool phonetic = entry.GetProperty("phonetic").GetBoolean();
                if (entry.EnumerateObject().Count() != 3 ||
                    phonetic && (term.Length < 3 || term.Any(c => c is < '가' or > '힣')))
                    throw new InvalidDataException("Phonetic matching requires at least three Hangul syllables.");
                words.Add(new(term, aliases, phonetic));
            }
            return new(desktop, web, TimeSpan.FromSeconds(idle), TimeSpan.FromSeconds(mobile), words.ToArray());
        }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or FormatException or InvalidOperationException)
        {
            throw new InvalidDataException("Invalid Assets/speech.json.", error);
        }
    }
}
