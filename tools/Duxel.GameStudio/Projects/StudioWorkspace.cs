using System.Diagnostics;

namespace Duxel.GameStudio.Projects;

internal sealed class RevisionConflict(string current) : InvalidOperationException(
    $"The project changed. Read revision {current} before editing or building again.")
{
    public string Current { get; } = current;
}

/// <summary>The scene, scripts, assets and play test are authored. Build inputs and caches are separate.
/// All requests for one project take an exclusive project lock, including across Studio processes.</summary>
internal sealed class StudioWorkspace
{
    public string Root { get; }
    public string Output { get; }
    public bool AllowCode { get; }

    public StudioWorkspace(string root, bool allowCode)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        Root = Directory.CreateDirectory(Path.GetFullPath(root)).FullName;
        CheckEntry(Root);
        Output = Child(Root, ".duxel");
        Directory.CreateDirectory(Output);
        AllowCode = allowCode;
    }

    internal static void CheckEntry(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException($"Links and junctions are not project inputs: {Path.GetFileName(path)}");
    }

    // Callers supply either literals or a name already checked by ProjectPath.
    internal static string Child(string root, string name)
    {
        string path = Path.Combine(root, name);
        try { CheckEntry(path); }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
        return path;
    }

    public string Folder(string project) => Child(Root, ProjectPath.Project(project));

    public string PlateRoot(string project) => Child(Child(Output, "plates"), ProjectPath.Project(project));

    public string[] List()
    {
        var names = new List<string>();
        foreach (var dir in new DirectoryInfo(Root).EnumerateDirectories())
        {
            if (dir.Name.StartsWith('.') || dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
            if (!File.Exists(Path.Combine(dir.FullName, ProjectFiles.ScenePath))) continue;
            try { names.Add(ProjectPath.Project(dir.Name)); }
            catch (ArgumentException) { } // Other directories in the parent aren't Studio projects.
        }
        return names.Order(StringComparer.Ordinal).ToArray();
    }

    public FileStream Lock(string project)
    {
        var path = Child(Output, ProjectPath.Project(project) + ".lock");
        return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    public ProjectFiles Read(string project, string? revision = null)
    {
        string folder = Folder(project);
        if (!Directory.Exists(folder)) throw new DirectoryNotFoundException($"Unknown project '{project}'.");
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        long bytes = 0;
        foreach (string key in new[] { ProjectFiles.ScenePath, ProjectFiles.TestPath })
        {
            string path = Child(folder, key);
            if (File.Exists(path)) ReadFile(path, key);
        }
        Scan("Scripts");
        Scan("Assets");
        Scan("Film");
        if (files.Count == 0) throw new InvalidDataException($"No Studio files in '{project}'.");
        var result = new ProjectFiles(project, files);
        if (revision != null && revision != result.Revision) throw new RevisionConflict(result.Revision);
        return result;

        void Scan(string relative)
        {
            string path = Child(folder, relative);
            if (!Directory.Exists(path)) return;
            foreach (var entry in new DirectoryInfo(path).EnumerateFileSystemInfos())
            {
                CheckEntry(entry.FullName);
                string key = relative + "/" + entry.Name;
                if (entry is DirectoryInfo)
                {
                    if (key.Count(c => c == '/') > 10) throw new InvalidDataException("Project nesting limit exceeded.");
                    Scan(key);
                }
                else if (ProjectPath.IsAsset(key) || key.EndsWith(".cs", StringComparison.Ordinal))
                    ReadFile(entry.FullName, key);
            }
        }

        void ReadFile(string path, string key)
        {
            ProjectPath.Validate(key);
            using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (files.Count >= ProjectFiles.MaxFiles || input.Length > ProjectFiles.MaxBytes - bytes)
                throw new InvalidDataException("Project exceeds 1024 files or 128 MiB.");
            byte[] contents = new byte[(int)input.Length];
            input.ReadExactly(contents);
            bytes += contents.Length;
            files.Add(key, contents);
        }
    }

    public ProjectFiles Create(string project, string starter) => Create(Starters.Create(project, starter));

    public ProjectFiles Create(ProjectFiles files)
    {
        string project = files.Name;
        string folder = Folder(project);
        if (Directory.Exists(folder) || File.Exists(folder)) throw new IOException($"'{project}' already exists.");
        files.Validate();
        var temp = ProjectIO.CreateTempSubdirectoryIn(Output, "create-");
        try
        {
            files.WriteTo(temp.FullName);
            ProjectIO.PublishDirectory(temp.FullName, folder);
        }
        finally { if (Directory.Exists(temp.FullName)) temp.Delete(recursive: true); }
        return files;
    }

    /// <summary>Validate the entire request in memory, then stage it and swap only touched files.
    /// Keep the original bytes until the written revision has been read back.</summary>
    public ProjectFiles Edit(string project, string revision, FileEdit[]? edits, BlockEdit[]? blocks, PaletteEntry[]? palette = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(revision);
        var current = Read(project, revision);
        return Commit(current, current.Apply(edits, blocks, palette));
    }

    public ProjectFiles Commit(ProjectFiles current, ProjectFiles next)
    {
        string project = current.Name, revision = current.Revision;
        if (next.Name != project) throw new ArgumentException("The candidate belongs to a different project.");
        if (current.Revision == next.Revision) return current;
        string folder = Folder(project);
        var temp = ProjectIO.CreateTempSubdirectoryIn(Output, "edit-");
        var restored = new Stack<(string File, string? Backup)>();
        bool keep = false;
        try
        {
            var paths = current.Files.Keys.Union(next.Files.Keys, StringComparer.Ordinal)
                .Where(p => current.Files.GetValueOrDefault(p) != next.Files.GetValueOrDefault(p)).ToArray();
            var plan = new List<(string Path, string? Backup, string? Replacement)>();
            foreach (string key in paths)
            {
                string target = Path.Combine(folder, key);
                string? replacement = null;
                string? backup = current.Files.ContainsKey(key) ? Path.Combine(temp.FullName, $"{plan.Count}.old") : null;
                if (next.Files.TryGetValue(key, out var data))
                {
                    replacement = Path.Combine(temp.FullName, $"{plan.Count}.new");
                    File.WriteAllBytes(replacement, data);
                }
                string parent = folder;
                foreach (string part in key.Split('/')[..^1])
                    parent = Directory.CreateDirectory(Child(parent, part)).FullName;
                CheckTarget(target, backup != null);
                plan.Add((target, backup, replacement));
            }
            Read(project, revision);
            foreach (var (path, backup, replacement) in plan)
            {
                if (backup != null && replacement != null) File.Replace(replacement, path, backup);
                else if (backup != null) File.Move(path, backup);
                else File.Move(replacement!, path);
                restored.Push((path, backup));
            }
            return Read(project, next.Revision);
        }
        catch
        {
            keep = true;
            while (restored.TryPop(out var item))
                if (item.Backup == null) File.Delete(item.File);
                else File.Move(item.Backup, item.File, overwrite: true);
            keep = false;
            throw;
        }
        finally { if (!keep) temp.Delete(recursive: true); }

        static void CheckTarget(string path, bool exists)
        {
            if (exists) CheckEntry(path);
            else if (File.Exists(path) || Directory.Exists(path))
                throw new IOException($"Path already in use: {Path.GetFileName(path)}");
        }
    }
}

internal static partial class ProjectIO
{
    public static DirectoryInfo CreateTempSubdirectoryIn(string root, string prefix) =>
        Directory.CreateDirectory(Path.Combine(root, prefix + Guid.NewGuid().ToString("N")));

    /// <summary>Windows can hold the DLLs of a killed process for a moment after it exits. Retry the
    /// deletion so that cancellation leaves no files behind and reports its own result.</summary>
    public static async Task DeleteWhenReleasedAsync(this DirectoryInfo folder)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                folder.Delete(recursive: true);
                return;
            }
            catch (Exception e) when ((e is IOException or UnauthorizedAccessException) && watch.Elapsed < TimeSpan.FromSeconds(10)) { }
            await Task.Delay(50);
            if (!Directory.Exists(folder.FullName)) return;
        }
    }

    public static void WriteTo(this ProjectFiles files, string folder, Func<string, bool>? include = null)
    {
        foreach (var (path, data) in files.Files)
        {
            if (include != null && !include(path)) continue;
            string full = Path.Combine(folder, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllBytes(full, data);
        }
    }
}
