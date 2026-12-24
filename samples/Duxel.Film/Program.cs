using System.Text.Json;
using Duxel.Core;
using Duxel.Game.Content;
using Duxel.Platform.Linux;
using Duxel.Platform.Windows;

if (args is ["mesh-pack", var source, var target]) return MeshPack.Run(source, target);
if (args.Length >= 2 && args[0] is "loop-preview" or "loop") return LakeExport.Run(args);
if (args is ["loop-compare", var folder, .. { Length: <= 1 } scene])
    return LakeExport.Compare(Path.GetFullPath(folder), scene is [var light] ? Enum.Parse<LakeLight>(light, ignoreCase: true) : LakeLight.Moonlight);
if (args.Length is < 2 or > 6 || args[0] is not ("preview" or "movie" or "range" or "remix"))
{
    Console.WriteLine("Duxel.Film mesh-pack INPUT.glb OUTPUT.glb");
    Console.WriteLine("Duxel.Film preview OUTPUT [FRAME] [ASSET_DIRECTORY]");
    Console.WriteLine("Duxel.Film movie OUTPUT [POSTER] [ASSET_DIRECTORY]");
    Console.WriteLine("Duxel.Film range OUTPUT START COUNT [POSTER] [ASSET_DIRECTORY]");
    Console.WriteLine("Duxel.Film remix OUTPUT SOURCE_MP4 [ASSET_DIRECTORY]");
    Console.WriteLine("Duxel.Film loop-preview|loop OUTPUT [Moonlight|Daybreak|Morning] [--master]");
    Console.WriteLine("Duxel.Film loop-compare OUTPUT [Moonlight|Daybreak|Morning]");
    return 2;
}

using var linux = OperatingSystem.IsLinux() ? new LinuxPlatformTextBackend() : null;
IPlatformTextBackend text = (IPlatformTextBackend?)linux ?? WindowsPlatformTextBackend.Instance;
var assets = args.ElementAtOrDefault(args[0] == "range" ? 5 : 3) ?? Path.Join(AppContext.BaseDirectory, "Assets");
var project = new FilmProject(assets, text);
var film = new Production().Create(project);
int Index(int i, int fallback) => args.Length > i ? int.Parse(args[i]) : fallback;
int middle = film.Format.Frames / 2;
var request = args[0] switch
{
    "preview" => new FilmRequest(FilmAction.Preview, Index(2, middle)),
    "movie" => new FilmRequest(FilmAction.Render, Poster: Index(2, middle)),
    "range" when args.Length >= 4 => new FilmRequest(FilmAction.Render, int.Parse(args[2]),
        int.Parse(args[3]), Index(4, int.Parse(args[2]))),
    "remix" when args.Length >= 3 => new FilmRequest(FilmAction.ReplaceAudio),
    _ => throw new ArgumentException("Check the number of arguments.")
};
var result = FilmExport.Run(film, request, Path.GetFullPath(args[1]), args[0] == "remix" ? args[2] : null);
Console.WriteLine(JsonSerializer.Serialize(result));
return 0;
