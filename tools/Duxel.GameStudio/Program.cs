using System.ComponentModel;
using System.Runtime.InteropServices;
using Duxel.App;
using Duxel.Game;
using Duxel.Game.Content;
using Duxel.GameStudio;
using Duxel.GameStudio.Projects;

if (args is ["--help" or "-h"])
{
    Console.WriteLine(ProjectCommand.Help);
    return;
}

if (args is ["--build-info"])
{
    Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(PlayerCompiler.HostBuild, System.Text.Json.JsonSerializerOptions.Web));
    return;
}

// Plain --verify stays read-only. Running film commands also requires a plan and explicit trust.
string? filmCheck = args is ["--project", _, "--verify", _, "--film-check", var plan, "--allow-code"]
    ? Path.GetFullPath(plan) : null;
bool projectEditor = filmCheck != null || args is ["--project", _] or ["--project", _, "--verify", _];
if (!projectEditor && args is ["--new" or "--project" or "--mcp" or "--mcp-config" or "--update-feed" or "--init-update-key", ..])
{
    if (args is ["--project", _, "--play"])
        ReleaseToolConsole();
    try { Environment.ExitCode = await ProjectCommand.RunAsync(args); }
    catch (OperationCanceledException) { Environment.ExitCode = 130; }
    catch (Exception error) { Console.Error.WriteLine(error.Message); Environment.ExitCode = 1; }
    return;
}

var projects = new ProjectBrowser();
var project = projectEditor ? projects.Open(args[1], null) ?? throw new ArgumentException("Supply a project folder.") : null;
string? scene = project?.ScenePath, output = null;
bool play = false;
int? frames = null;
for (int i = projectEditor ? 2 : 0; i < (filmCheck == null ? args.Length : 4); i++)
{
    switch (args[i])
    {
        case "--verify" when i + 1 < args.Length: output = Path.GetFullPath(args[++i]); break;
        case "--play": play = true; break;
        case "--benchmark" when i + 1 < args.Length: frames = int.Parse(args[++i]); break;
        case "--scene" when i + 1 < args.Length: scene = args[++i]; break;
        default: throw new ArgumentException("Use --scene <template or YAML>, --play, --benchmark <frames> or --verify <output>.");
    }
}

if (output != null && (frames != null || play || scene != null && !projectEditor) || play && frames != null)
    throw new ArgumentException("Run --verify, --play and --benchmark separately. Verification runs all templates.");
if (output == null && frames == null)
    ReleaseToolConsole();
if (frames != null) scene ??= "City";
var editor = scene == null || StudioScenes.Templates.Contains(scene)
    ? new SceneEditor(StudioScenes.New(scene ?? "Grove")) : SceneEditor.Open(scene);
var check = output == null ? null : new StudioVerification(output, filmCheck);
using var benchmark = frames is { } n ? new StudioBenchmark(editor, n) : null;
using var gamepad = new GamepadDevice();
using var screen = new StudioScreen(editor, output, play, check == null)
{
    Project = project,
    Projects = projects,
    ScriptedCapture = check != null,
    ReadGamepad = check == null ? gamepad.Poll : null,
    ClosePlayer = DuxelApp.Exit,
    AfterFrame = check == null ? null : check.Advance
};
var options = GameWindow.Options(benchmark != null ? benchmark : screen,
    play ? editor.Document.Name : "Duxel Studio", 1440, 900);
try
{
    DuxelApp.Run(options with
    {
        Renderer = options.Renderer with { CollectFrameMetrics = !play },
        Window = options.Window with
        {
            IconData = LoadStudioIcon(),
            WindowCreated = benchmark == null ? null : benchmark.WindowCreated,
            CanClose = play || check != null || benchmark != null ? null : screen.CanClose
        },
        Frame = options.Frame with { Capture = check?.Capture }
    });
    if (check != null && !check.Complete) throw new InvalidOperationException("Studio verification did not finish.");
}
catch (Exception error) when (filmCheck != null && error is ArgumentException or InvalidOperationException or InvalidDataException or IOException)
{
    Console.Error.WriteLine(error.Message);
    Environment.ExitCode = 1;
    return;
}
if (benchmark != null && !benchmark.Complete) throw new InvalidOperationException("Benchmark interrupted.");

static void ReleaseToolConsole()
{
    if (!OperatingSystem.IsWindows()) return;

    // Explorer can start the console-based dotnet tool shim directly. Detach only
    // from a console created for this process. Never touch a shared terminal.
    if (GetConsoleProcessList(out uint owner, 1) == 1 && owner == Environment.ProcessId && !FreeConsole())
        throw new Win32Exception(Marshal.GetLastWin32Error());

    [DllImport("kernel32.dll")]
    static extern uint GetConsoleProcessList(out uint processId, uint capacity);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool FreeConsole();
}

static byte[] LoadStudioIcon()
{
    using var stream = typeof(StudioVerification).Assembly.GetManifestResourceStream("Duxel.GameStudio.ico")
        ?? throw new InvalidOperationException("The Studio icon was not packaged.");
    var data = new byte[checked((int)stream.Length)];
    stream.ReadExactly(data);
    return data;
}
