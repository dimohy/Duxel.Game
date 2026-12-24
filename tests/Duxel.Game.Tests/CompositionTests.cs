using System.Numerics;
using Duxel.App;
using Duxel.Game;

internal static partial class Program
{
    private static void CompositionTests()
    {
        var graph = new ObjectHierarchy([new("blades","mill"), new("lamp"), new("shaft","mill"),
            new("mill","house"), new("house"), new("porch","house")]);
        Check(graph.Count == 6 && graph.Contains(4, 0) && graph.Contains(3, 0) && !graph.Contains(3, 1)
            && !graph.Contains(3, 5) && graph.Contains(0, 0) && graph.IndexOf("lamp") == 1, "Transitive part membership");
        var poses = Enumerable.Repeat(Matrix4x4.Identity, graph.Count).ToArray();
        poses[4] = Matrix4x4.CreateTranslation(10, 20, 30);
        poses[3] = Matrix4x4.CreateTranslation(2, 1, 0);
        poses[0] = Matrix4x4.CreateRotationZ(MathF.PI / 2);
        graph.Compose(poses, poses);
        Check(Vector3.Distance(Vector3.Transform(Vector3.UnitX, poses[0]), new(12, 22, 30)) < .0001f
            && Vector3.Transform(Vector3.UnitX, poses[2]) == new Vector3(13, 21, 30)
            && poses[5] == poses[4] && poses[1].IsIdentity, "Rotate a component, place its assembly and move their parent");
        Throws<ArgumentException>(() => new ObjectHierarchy([new("a","b"), new("b","a")]), "Reject an ownership cycle");
        Throws<ArgumentException>(() => new ObjectHierarchy([new("a","a")]), "Reject self-parenting");
        Throws<ArgumentException>(() => new ObjectHierarchy([new("a"), new("a")]), "Reject an ambiguous object key");
        Throws<ArgumentException>(() => new ObjectHierarchy([new("a","b")]), "Reject unknown parent");
        Throws<ArgumentException>(() => graph.Compose(poses, poses.AsSpan(1)), "Require a complete output pose");
        var chain = new ObjectHierarchy(Enumerable.Range(0, 10000).Select(i => new ObjectNode(i.ToString(), i == 9999 ? null : (i + 1).ToString())));
        Check(chain.ParentFirst[0] == 9999 && chain.Contains(9999, 0), "Deep hierarchies do not recurse");
        var display = new GameDisplay();
        Check(display.VSync && display.Mode == GameWindowMode.Windowed && !display.Attached, "Windowed VSync defaults without a display");
        display.VSync = false;
        display.CycleMode();
        Check(!display.VSync && display.Mode == GameWindowMode.FullWindow, "Full window preserves pacing");
        display.CycleMode();
        Check(display.Mode == GameWindowMode.Fullscreen, "Switch to monitor fullscreen");
        display.CycleMode();
        Check(display.Mode == GameWindowMode.Windowed && !display.VSync, "Restore windowed mode");
        Throws<ArgumentOutOfRangeException>(() => display.Mode = (GameWindowMode)99, "Reject unknown display modes");
        var options = new DuxelAppOptions { Screen = new Screen(_ => { }), Window = new() { TargetFrameRate = 30 } };
        Check(display.TargetFrameRate == 0 && display.Bind(options).Window.TargetFrameRate == 30 && display.TargetFrameRate == 30,
            "Take the frame rate from the window options");
        display.TargetFrameRate = 60;
        Check(display.Bind(options).Window.TargetFrameRate == 60, "Prefer the frame rate that the game has set");
        Throws<ArgumentOutOfRangeException>(() => display.TargetFrameRate = -1, "Reject a negative frame rate");
    }
}
