using System.Text.Json;
using Duxel.Core;
using Duxel.Game.Content;
using Duxel.Platform.Linux;
using Duxel.Platform.Windows;

Console.OutputEncoding = System.Text.Encoding.UTF8;
var request = JsonSerializer.Deserialize<FilmRequest>(File.ReadAllBytes("request.json"))
    ?? throw new InvalidDataException("Missing film request.");
using var linux = OperatingSystem.IsLinux() ? new LinuxPlatformTextBackend() : null;
IPlatformTextBackend text = (IPlatformTextBackend?)linux ?? WindowsPlatformTextBackend.Instance;
IFilmScript script = new Production();
using var scriptResources = script as IDisposable;
var film = script.Create(new FilmProject(Path.GetFullPath("Film/Assets"), text, File.ReadAllText("plates.txt"))
{
    AllowProxyPlates = request.Action == FilmAction.Preview && request.AllowProxyPlates
});
var clock = System.Diagnostics.Stopwatch.StartNew();
var result = FilmExport.Run(film, request, Path.GetFullPath("result"), args.SingleOrDefault(), frameWritten: (done, total) =>
{
    if (done >= total || done > 1 && clock.ElapsedMilliseconds < 1000) return;
    Console.WriteLine(FormattableString.Invariant($"DUXEL_FRAME {done} {total}"));
    clock.Restart();
});
File.WriteAllBytes("result.json", JsonSerializer.SerializeToUtf8Bytes(result));
