using Duxel.App;
using Duxel.Game.Content;
using Duxel.GameStudio;

internal sealed class StudioVerification
{
    private int _scene;
    private int _frames;
    private readonly string _folder;
    private readonly List<string> _summary = [];
    public DuxelFrameCapture Capture { get; } = new();
    public bool Complete { get; private set; }

    private readonly StudioFilmVerification? _filmCheck;

    public StudioVerification(string output, string? filmPlan = null)
    {
        if (Directory.Exists(output) && Directory.EnumerateFileSystemEntries(output).Any())
            throw new IOException("Use a new verification directory.");
        _folder = Directory.CreateDirectory(output).FullName;
        if (filmPlan != null) _filmCheck = new(filmPlan, _folder, Capture);
    }

    public void Advance(StudioScreen screen)
    {
        if (Complete) return;
        if (screen.Error != null) throw new InvalidOperationException(screen.Error);
        if (_filmCheck != null)
        {
            if (_filmCheck.Advance(screen))
            {
                Complete = true;
                DuxelApp.Exit();
            }
            else DuxelApp.RequestFrame();
            return;
        }
        if (screen.Project != null)
        {
            _frames++;
            var film = screen.Project as IStudioFilmProject;
            if (_frames == 8)
            {
                if (film?.HasFilm == true && (!screen.InFilmEditor || film.LastFilm != null && !screen.HasFilmPoster))
                    throw new InvalidDataException("The editor did not display the project film.");
                if (film?.HasFilm != true && screen.Project.Frame != null && !screen.ShowingProjectFrame)
                    throw new InvalidDataException("The editor did not display the saved MCP capture.");
                if (!Capture.Request(image => DuxelFrameCapture.SavePng(Path.Combine(_folder, "Project.png"), image)))
                    throw new InvalidOperationException("Pending editor capture.");
            }
            if (_frames == 11)
            {
                if (film?.HasFilm == true) screen.EditFilmSource(film.FilmSources[0]);
                else screen.EditScript("Game.cs");
            }
            if (_frames == 15 && (!screen.EditingCode || screen.ScriptModified ||
                !Capture.Request(image => DuxelFrameCapture.SavePng(Path.Combine(_folder, "Code.png"), image))))
                throw new InvalidOperationException("The script editor did not present the clean source.");
            if (_frames > 17 && !Capture.Pending)
            {
                Complete = true;
                DuxelApp.Exit();
            }
            else DuxelApp.RequestFrame();
            return;
        }
        string key = StudioScenes.Templates[_scene];
        _frames++;
        if (_frames == 1)
        {
            var editor = new SceneEditor(StudioScenes.New(key));
            var source = SceneYaml.Write(editor.Document);
            editor.Rename("Verification");
            editor.Undo();
            if (source != SceneYaml.Write(editor.Document)) throw new InvalidDataException("Undo changed source data.");
            string path = Path.Combine(_folder, key + ".yaml");
            editor.Save(path);
            var loaded = SceneEditor.Open(path);
            if (source != SceneYaml.Write(loaded.Document)) throw new InvalidDataException("Scene serialization changed source data.");
            screen.Open(loaded);
            screen.ShowEffects = key == "Windpost";
        }
        if (_frames is 35 or 56)
        {
            string file = Path.Combine(_folder, key + (_frames == 35 ? "-editor.png" : "-play.png"));
            if (!Capture.Request(image => DuxelFrameCapture.SavePng(file, image)))
                throw new InvalidOperationException("Previous capture is still pending.");
        }
        if (_frames == 37)
        {
            screen.Play();
            screen.ShowEffects = key == "Grove";
            screen.ExpandedProfile = key == "Windpost";
        }
        if (_frames >= 61 && screen.Ticks >= 10 && !Capture.Pending)
        {
            var metrics = screen.Metrics;
            if (metrics.PresentationSequence == 0 || metrics.DynamicUploadBytes == 0 || metrics.FramebufferSize.Width <= 0 ||
                !metrics.ProfilingEnabled || metrics.DrawCalls == 0 || screen.ProfileSamples < 5)
                throw new InvalidOperationException("Missing native presentations or profiler samples.");
            if (key == "Grove" && (metrics.GpuParticleCount != 72 || metrics.GpuParticleInitialUploadBytes != 0))
                throw new InvalidOperationException("Missing GPU fireflies or repeated particle uploads.");
            if (key is "Grove" or "City" && metrics.SpriteInstances < 1)
                throw new InvalidOperationException("Missing GPU sprite stream.");
            if (screen.Game is WindpostGame flight && (metrics.DepthAllocatedBytes == 0 ||
                metrics.MeshInstances < 100 || metrics.MeshInstances <= metrics.MeshDrawCalls || metrics.MeshDrawCalls == 0 ||
                metrics.MeshTriangles < 1000 || metrics.MeshGeometryUploadBytes != 0 || metrics.MeshInstanceUploadBytes == 0 ||
                flight.Culled == 0 || metrics.ShadowDrawCalls == 0 || metrics.MeshPostPasses != 1 || metrics.MeshEffectTargetBytes == 0))
                throw new InvalidOperationException("Missing depth, resident meshes, instanced geometry or culling.");
            _summary.Add($"PASS {key} frames={_frames} ticks={screen.Ticks} presented={metrics.PresentationSequence} " +
                $"size={metrics.FramebufferSize.Width}x{metrics.FramebufferSize.Height} MSAA={metrics.MsaaSamples} " +
                $"draws={metrics.DrawCalls} upload={metrics.DynamicUploadBytes} GPUus={metrics.GpuRenderMicroseconds:F1}" +
                (metrics.GpuParticleCount == 0 ? "" : $" particles={metrics.GpuParticleCount}") +
                (metrics.SpriteInstances == 0 ? "" : $" sprites={metrics.SpriteInstances}") +
                (metrics.MeshDrawCalls == 0 ? "" : $" meshes={metrics.MeshInstances} triangles={metrics.MeshTriangles} " +
                    $"batches={metrics.MeshDrawCalls} geometry={metrics.MeshGeometryUploadBytes} instances={metrics.MeshInstanceUploadBytes} " +
                    $"shadows={metrics.ShadowDrawCalls} post={metrics.MeshPostPasses} effects={metrics.MeshEffectTargetBytes}"));
            foreach (string suffix in new[] { "-editor.png", "-play.png" })
                if (!File.Exists(Path.Combine(_folder, key + suffix))) throw new IOException("Missing frame capture.");
            screen.Stop();
            _frames = 0;
            if (++_scene == StudioScenes.Templates.Length)
            {
                File.WriteAllLines(Path.Combine(_folder, "result.txt"), _summary);
                foreach (var record in _summary) Console.WriteLine(record);
                Complete = true;
                DuxelApp.Exit();
                return;
            }
        }
        if (_frames > 600) throw new TimeoutException($"Simulation '{key}' did not advance.");
        DuxelApp.RequestFrame();
    }
}
