#if DUXEL_SPEECH
using Duxel.Speech;

namespace Duxel.Game;

internal sealed class StudioSpeech(MoonshineTiny model, SpeechLexicon lexicon) : IGameSpeechModel
{
    public string Backend => model.DeviceName;

    public static async Task<IGameSpeechModel> Open(GameSpeechSettings settings, string save,
        GameSpeechLanguage language, CancellationToken token)
    {
        var selected = language == GameSpeechLanguage.Korean ? SpeechLanguage.Korean : SpeechLanguage.English;
        string file = selected == SpeechLanguage.Korean ? "ko/tiny.dat" : "en/tiny.dat";
        var lexicon = new SpeechLexicon(settings.Words.Select(x => new SpeechTerm(x.Term, x.Aliases, x.Phonetic)));
#if DUXEL_BROWSER
        var model = await MoonshineTiny.OpenAsync(selected, new Uri(settings.Web + file, UriKind.Relative), cancellationToken: token);
#else
        var model = await MoonshineTiny.OpenAsync(selected, new Uri(settings.Desktop, file), Path.Combine(save, "speech"), token);
#endif
        return new StudioSpeech(model, lexicon);
    }

    public async Task<string> RecognizeAsync(ReadOnlyMemory<short> samples, CancellationToken token)
    {
        var result = await model.RecognizeAsync(samples, token);
        // Discard cut-off generation, low-confidence noise and invalid byte
        // sequences. A game may still enforce a stricter message policy.
        if (!result.Complete || result.MeanLogProbability < -1.25f || result.Text.Contains('\uFFFD') ||
            !result.Text.Any(char.IsLetterOrDigit)) return "";
        return lexicon.Correct(result.Text);
    }

    public ValueTask DisposeAsync() => model.DisposeAsync();
}
#endif
