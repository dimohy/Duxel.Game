namespace Duxel.GameStudio.Projects;

internal static class FilmStarters
{
    internal const string Script = "Film/Scripts/Production.cs";
    internal const string Document = "Film/Assets/film.json";
    public static readonly string[] Names = ["lantern", "model", "blank"];

    public static ProjectFiles Create(string project, string starter)
    {
        if (!Names.Contains(starter)) throw new ArgumentException($"Choose {string.Join(", ", Names)}.");
        var files = new Dictionary<string, byte[]>(Starters.Create(project, "blank").Files, StringComparer.Ordinal);
        var source = typeof(FilmStarters).Assembly;
        foreach (string name in source.GetManifestResourceNames())
        {
            bool asset = name.StartsWith("film/assets/", StringComparison.Ordinal);
            bool script = name.StartsWith("film/scripts/", StringComparison.Ordinal);
            if (!asset && !script) continue;
            if (starter != "lantern" && (starter != "model" || !asset || name.EndsWith("/film.json", StringComparison.Ordinal)))
                continue;
            string path = (asset ? "Film/Assets/" : "Film/Scripts/") + Path.GetFileName(name);
            using var input = source.GetManifestResourceStream(name)!;
            byte[] data = new byte[checked((int)input.Length)];
            input.ReadExactly(data);
            files.Add(path, data);
        }
        if (starter != "lantern")
        {
            files.Add(Script, ProjectFiles.Utf8.GetBytes("""
                using Duxel.Game;
                using Duxel.Game.Content;

                internal sealed class Production : IFilmScript
                {
                    public Film Create(FilmProject project) =>
                        project.Create(project.Read(), (scene, format) =>
                        {
                            var color = FilmProject.Color(scene.Background);
                            return (surface, time) => surface.Clear(color);
                        });
                }
                """));
            files.Add(Document, ProjectFiles.Utf8.GetBytes(starter == "model" ? """
                {
                  "width": 540, "height": 720, "frameRate": 30, "frames": 44,
                  "scenes": [
                    { "name": "Walk", "start": 0, "end": 44, "model": "Wayfarer.glb", "camera": 1,
                      "sun": [0.7, 0.54, 0.71], "ambient": 0.51, "intensity": 0.78 }
                  ]
                }
                """ : """
                {
                  "width": 640, "height": 360, "frameRate": 24, "frames": 72,
                  "scenes": [
                    { "name": "First", "start": 0, "end": 72, "background": "#15233a" }
                  ]
                }
                """));
        }
        if (!files.ContainsKey(Script) || !files.ContainsKey(Document))
            throw new InvalidDataException("The film starter is incomplete.");
        return new(project, files);
    }
}
