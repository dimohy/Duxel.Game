namespace Duxel.GameStudio.Projects;

/// <summary>Turn the editor's folder selection into the same project the CLI and MCP server see.</summary>
internal sealed class ProjectBrowser : IStudioProjects
{
    public IReadOnlyList<StudioStarter> Starters { get; } =
        [.. Projects.Starters.Catalog, new("film", "Film   /   Blank timeline")];

    public IStudioProject? Open(string path, string? starter)
    {
        string folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (starter == null && !Directory.Exists(folder))
        {
            if (!string.Equals(Path.GetFileName(folder), ProjectFiles.ScenePath, StringComparison.OrdinalIgnoreCase))
                return null;
            folder = Path.GetDirectoryName(folder)!;
            if (!File.Exists(Path.Combine(folder, ProjectFiles.MainPath))) return null;
        }
        string project = ProjectPath.Project(Path.GetFileName(folder));
        if (starter != null)
        {
            var workspace = new StudioWorkspace(Path.GetDirectoryName(folder)!, true);
            using var lease = workspace.Lock(project);
            if (starter == "film") workspace.Create(FilmStarters.Create(project, "blank"));
            else workspace.Create(project, starter);
        }
        else if (!File.Exists(Path.Combine(folder, ProjectFiles.ScenePath)) ||
            !File.Exists(Path.Combine(folder, ProjectFiles.MainPath)))
            throw new InvalidDataException("Choose a project folder with scene.yaml and Scripts/Game.cs.");
        return new ProjectSession(folder);
    }
}
