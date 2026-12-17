using Duxel.Game;

namespace Duxel.GameStudio.Projects;

internal static partial class PlayerCompiler
{
    // Keep the Opus dependency, microphone code and worklet out of non-voice games.
    private static string VoiceBuild(ProjectFiles files, string dir, bool web)
    {
        if (!files.Files.TryGetValue(GameVoiceSettings.Asset, out var bytes)) return "";
        _ = GameVoiceSettings.Parse(bytes);
        const string notice = "ThirdParty/Concentus-LICENSE.txt";
        File.Copy(Path.Combine(AppContext.BaseDirectory, notice), Path.Combine(dir, notice));
        string asset = "";
        if (web)
        {
            const string worker = "wwwroot/duxel/voice-worklet.js";
            Directory.CreateDirectory(Path.Combine(dir, "wwwroot/duxel"));
            File.WriteAllText(Path.Combine(dir, worker), Starters.Resource("player/web/voice-worklet.js"));
            asset = $"""<Content Include="{worker}" CopyToPublishDirectory="PreserveNewest" />""";
        }
        return $$"""
            <PropertyGroup>
              <DefineConstants>$(DefineConstants);DUXEL_VOICE</DefineConstants>
            </PropertyGroup>
            <ItemGroup>
              <PackageReference Include="Concentus" Version="[2.2.3]" />
              {{asset}}
            </ItemGroup>
            """;
    }
}
