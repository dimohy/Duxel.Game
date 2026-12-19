using Duxel.Game;

namespace Duxel.GameStudio.Projects;

internal static partial class PlayerCompiler
{
    // Opt in to music and microphone independently. Only voice needs a worklet.
    private static string VoiceBuild(ProjectFiles files, string dir, bool web)
    {
        bool voice = files.Files.TryGetValue(GameVoiceSettings.Asset, out var bytes);
        bool music = files.Files.ContainsKey(OpusTrack.Asset);
        if (!voice && !music) return "";
        if (voice) _ = GameVoiceSettings.Parse(bytes);
        bool speech = voice && files.Files.ContainsKey(GameSpeechSettings.Asset);
        string symbols = (voice ? ";DUXEL_VOICE" : "") + (music ? ";DUXEL_MUSIC" : "") + (speech ? ";DUXEL_SPEECH" : "");
        const string notice = "ThirdParty/Concentus-LICENSE.txt";
        File.Copy(Path.Combine(AppContext.BaseDirectory, notice), Path.Combine(dir, notice));
        string asset = "";
        if (web && voice)
        {
            const string worker = "wwwroot/duxel/voice-worklet.js";
            Directory.CreateDirectory(Path.Combine(dir, "wwwroot/duxel"));
            File.WriteAllText(Path.Combine(dir, worker), Starters.Resource("player/web/voice-worklet.js"));
            asset = $"""<Content Include="{worker}" CopyToPublishDirectory="PreserveNewest" />""";
        }
        return $$"""
            <PropertyGroup>
              <DefineConstants>$(DefineConstants){{symbols}}</DefineConstants>
            </PropertyGroup>
            <ItemGroup>
              {{(voice || !web ? "<PackageReference Include=\"Concentus\" Version=\"[2.2.3]\" />" : "")}}
              {{(speech ? "<PackageReference Include=\"Duxel.Speech\" Version=\"[__RUNTIME__]\" />" : "")}}
              {{asset}}
            </ItemGroup>
            """;
    }
}
