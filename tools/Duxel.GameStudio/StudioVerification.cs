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

    public StudioVerification(string output)
    {
        if (Directory.Exists(output) && Directory.EnumerateFileSystemEntries(output).Any())
            throw new IOException("Use a new verification directory.");
        _folder = Directory.CreateDirectory(output).FullName;
    }

    public void Advance(StudioScreen screen)
    {
        if (Complete) return;
        if (screen.Error != null) throw new InvalidOperationException(screen.Error);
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
        }
        if (_frames is 4 or 25)
        {
            string file = Path.Combine(_folder, key + (_frames == 4 ? "-editor.png" : "-play.png"));
            if (!Capture.Request(image => FramePng.Save(file, image)))
                throw new InvalidOperationException("Previous capture is still pending.");
        }
        if (_frames == 6) screen.Play();
        if (_frames >= 30 && screen.Ticks >= 10 && !Capture.Pending)
        {
            var metrics = screen.Metrics;
            if (metrics.PresentationSequence == 0 || metrics.DynamicUploadBytes == 0 || metrics.FramebufferSize.Width <= 0)
                throw new InvalidOperationException("Missing native presentations.");
            if (screen.Game is WindpostGame flight && (metrics.DepthAllocatedBytes == 0 ||
                metrics.MeshInstances < 100 || metrics.MeshInstances <= metrics.MeshDrawCalls || metrics.MeshDrawCalls == 0 ||
                metrics.MeshTriangles < 1000 || metrics.MeshGeometryUploadBytes != 0 || metrics.MeshInstanceUploadBytes == 0 ||
                flight.Culled == 0))
                throw new InvalidOperationException("Missing depth, resident meshes, instanced geometry or culling.");
            _summary.Add($"PASS {key} frames={_frames} ticks={screen.Ticks} presented={metrics.PresentationSequence} " +
                $"size={metrics.FramebufferSize.Width}x{metrics.FramebufferSize.Height} MSAA={metrics.MsaaSamples} " +
                $"draws={metrics.DrawCalls} upload={metrics.DynamicUploadBytes} GPUus={metrics.GpuRenderMicroseconds:F1}" +
                (metrics.MeshDrawCalls == 0 ? "" : $" meshes={metrics.MeshInstances} triangles={metrics.MeshTriangles} " +
                    $"batches={metrics.MeshDrawCalls} geometry={metrics.MeshGeometryUploadBytes} instances={metrics.MeshInstanceUploadBytes}"));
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
