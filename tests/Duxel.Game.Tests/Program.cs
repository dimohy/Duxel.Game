using Duxel.Core;

internal static partial class Program
{
    private static int _passes;

    public static int Main(string[] args)
    {
        if (args is ["--studio-controls", var directory])
        {
            StudioControlTests(directory);
            return 0;
        }
        RuntimeTests();
        ScriptTests();
        GamepadTests();
        GraphicsTests();
        MeshTests();
        VoxelTests();
        GltfTests();
        PhysicsTests();
        ContentTests();
        GroveTests();
        MarbleTests();
        CityTests();
        WindpostTests();
        var dir = Directory.CreateTempSubdirectory("duxel-studio-");
        try
        {
            AudioTests(dir.FullName, args.Contains("--audio"));
            StudioTests(dir.FullName);
            ProjectEditorTests(dir.FullName);
        }
        finally { if (!dir.EnumerateFileSystemInfos().Any()) dir.Delete(); }
        if (args.Contains("--graphics"))
        {
            MeshGpuTests();
            MeshEffectTests(1);
            MeshEffectTests(4);
            StudioControlTests();
        }
        Console.WriteLine($"PASS {_passes} game checks.");
        return 0;
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
        _passes++;
        Console.WriteLine("PASS " + message);
    }

    private static void Throws<T>(Action test, string message) where T : Exception
    {
        try { test(); }
        catch (T) { Check(true, message); return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}: {message}");
    }

    private static UiContext Context() =>
        new(new(1, 1, UiTextureFormat.Rgba8Unorm, [255, 255, 255, 255],
            new Dictionary<int, UiGlyphInfo>(), new Dictionary<uint, float>(), 16, 0, 0, -1), new(1), new(2));

    private sealed class Screen(Action<UiImmediateContext> draw) : UiScreen
    {
        public override void Render(UiImmediateContext ui) => draw(ui);
    }

    private static UiDrawData Draw(UiContext context, Action<UiImmediateContext> action)
    {
        var input = new UiInputState(new(400, 300), false, false, false, false, false, false, 0, 0, [], [], default, default);
        context.NewFrame(new(1f / 60, new(1280, 720), new(1, 1)), input, new(0, 0, 1280, 720), UiTextSettings.Default);
        context.Render(new Screen(action));
        return context.GetDrawData();
    }
}
