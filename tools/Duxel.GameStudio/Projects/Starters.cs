using Duxel.Game.Content;

namespace Duxel.GameStudio.Projects;

internal static class Starters
{
    internal static readonly StudioStarter[] Catalog =
    [
        new("blank", "Blank project  ·  C#"),
        new("relay", "Signal Garden  ·  C# puzzle"),
        new("voxel", "Tidekeep  ·  C# voxels"),
        new("survival", "Emberwatch  ·  C# survival")
    ];
    public static readonly string[] Names = Catalog.Select(s => s.Id).ToArray();

    public static string Resource(string name)
    {
        using var input = typeof(Starters).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidDataException($"Missing Studio resource '{name}'.");
        using var reader = new StreamReader(input);
        return reader.ReadToEnd();
    }

    public static ProjectFiles Create(string project, string starter)
    {
        if (!Names.Contains(starter)) throw new ArgumentException($"Choose {string.Join(", ", Names)}.");
        string prefix = "starter/" + starter + "/";
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (string name in typeof(Starters).Assembly.GetManifestResourceNames())
        {
            if (!name.StartsWith(prefix, StringComparison.Ordinal)) continue;
            string path = name[prefix.Length..];
            string text = Resource(name);
            if (path == ProjectFiles.ScenePath && starter == "blank")
                text = SceneYaml.Write(SceneYaml.Parse(text) with { Name = project });
            files.Add(path, ProjectFiles.Utf8.GetBytes(text));
        }
        if (starter == "survival")
        {
            // Share island controls and terrain. Each mode supplies its own rules and play test.
            foreach (var (path, bytes) in Create(project, "voxel").Files)
                files.TryAdd(path, bytes);
        }
        if (starter == "voxel") files.Add(ProjectFiles.WorldPath, Island.Create());
        return new(project, files);
    }
}
