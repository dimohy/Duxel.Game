using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Duxel.Core;
using Duxel.Game;
using Duxel.Game.Content;

namespace Duxel.GameStudio.Projects;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record FileEdit([property: JsonRequired] string Path, string? Text = null, string? Find = null, bool Delete = false,
    string? Base64 = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record BlockEdit([property: JsonRequired] int X, [property: JsonRequired] int Y, [property: JsonRequired] int Z,
    [property: JsonRequired] byte Material, int Width = 1, int Height = 1, int Depth = 1)
{
    public int Volume()
    {
        static bool Valid(int start, int size) => size is > 0 and <= 256 && start >= -VoxelWorld.Limit &&
            start <= VoxelWorld.Limit - size;
        if (!Valid(X, Width) || !Valid(Y, Height) || !Valid(Z, Depth))
            throw new ArgumentException("Each box needs 1..256 blocks per axis inside the world.");
        return Width * Height * Depth;
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record PaletteEntry([property: JsonRequired] string Top, string? Side = null, string? Bottom = null)
{
    public VoxelMaterial Material() => new(Color(Top), Color(Side ?? Top), Color(Bottom ?? Side ?? Top));

    private static UiColor Color(string value)
    {
        if (value is not { Length: 7 } || value[0] != '#' ||
            !uint.TryParse(value.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint rgb))
            throw new ArgumentException("Use #RRGGBB for a voxel color.");
        return new((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
    }

    private static string Hex(UiColor color) =>
        $"#{color.Rgba & 255:X2}{(color.Rgba >> 8) & 255:X2}{(color.Rgba >> 16) & 255:X2}";

    public static PaletteEntry From(VoxelMaterial material) =>
        new(Hex(material.Top), Hex(material.Side), Hex(material.Bottom));
}

internal sealed record ProjectFile(string Path, int Bytes, string Sha256);

/// <summary>One build input. The revision covers the actual bytes, including externally edited assets.</summary>
internal sealed class ProjectFiles
{
    internal const string ScenePath = "scene.yaml", MainPath = "Scripts/Game.cs", WorldPath = "Assets/World.dxv";
    internal const string TestPath = "playtest.json";
    internal const int MaxFiles = 1024, MaxBytes = 128 * 1024 * 1024;
    internal static readonly UTF8Encoding Utf8 = new(false, true);
    public string Name { get; }
    public string Revision { get; }
    public ProjectFile[] Manifest { get; }
    public IReadOnlyDictionary<string, byte[]> Files { get; }

    public ProjectFiles(string name, Dictionary<string, byte[]> files)
    {
        Name = name;
        Files = files;
        if (files.Count > MaxFiles || files.Values.Sum(data => (long)data.Length) > MaxBytes)
            throw new InvalidDataException("Project exceeds 1024 files or 128 MiB.");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var manifest = new List<ProjectFile>(files.Count);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var (path, data) in files.OrderBy(e => e.Key, StringComparer.Ordinal))
        {
            ProjectPath.Validate(path);
            if (!names.Add(path)) throw new InvalidDataException($"Paths must be unique across platforms: {path}");
            if (!ProjectPath.IsAsset(path) || path == "Film/Assets/film.json")
                _ = Utf8.GetCharCount(data);
            byte[] digest = SHA256.HashData(data);
            manifest.Add(new(path, data.Length, Convert.ToHexStringLower(digest)));
            hash.AppendData(Utf8.GetBytes(path));
            hash.AppendData([0]);
            hash.AppendData(digest);
        }
        Manifest = manifest.ToArray();
        Revision = Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    public string ReadText(string path)
    {
        if (!Files.TryGetValue(path, out var bytes)) throw new InvalidDataException($"Missing project file '{path}'.");
        return Utf8.GetString(bytes).TrimStart('\uFEFF');
    }

    public SceneDocument Validate()
    {
        if (!Files.ContainsKey(MainPath)) throw new InvalidDataException($"Supply {MainPath} with a class Game : GameScript.");
        if (Files.ContainsKey(TestPath)) _ = PlayTest();
        if (Files.TryGetValue(GameVoiceSettings.Asset, out var voice)) _ = GameVoiceSettings.Parse(voice);
        if (Files.TryGetValue(GameSpeechSettings.Asset, out var speech))
        {
            if (voice == null) throw new InvalidDataException("Assets/speech.json requires Assets/voice.json.");
            _ = GameSpeechSettings.Parse(speech);
        }
        if (Files.TryGetValue(OpusTrack.Asset, out var music))
        {
            if (music.Length > 1024) throw new InvalidDataException("music.json must be at most 1 KiB.");
            ReadOnlyMemory<byte> json = music;
            if (json.Span.StartsWith("\uFEFF"u8)) json = json[3..];
            try
            {
                using var options = JsonDocument.Parse(json);
                var root = options.RootElement;
                if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 1 ||
                    !root.TryGetProperty("opus", out var opus) || opus.ValueKind != JsonValueKind.True)
                    throw new InvalidDataException("Assets/music.json expects a single boolean property opus set to true.");
            }
            catch (JsonException ex)
            {
                throw new InvalidDataException("Invalid JSON in Assets/music.json.", ex);
            }
        }
        if (Files.TryGetValue(GameRelease.Asset, out var config))
        {
            if (config.Length > 16384) throw new InvalidDataException("release.json must be at most 16 KiB.");
            _ = GameRelease.Parse(config);
        }
        if (Files.TryGetValue("Assets/game.ico", out var icon) &&
            (icon.Length < 22 || icon[0] != 0 || icon[1] != 0 || icon[2] != 1 || icon[3] != 0 ||
             icon[4] + icon[5] * 256 is not (>= 1 and <= 256)))
            throw new InvalidDataException("Assets/game.ico must be a Windows icon.");
        var doc = SceneYaml.Parse(ReadText(ScenePath));
        foreach (var node in doc.Entities)
        {
            if (node.Behavior is { } b)
            {
                if (!ProjectPath.Identifier(b)) throw new InvalidDataException($"Use a simple C# class name for '{node.Name}'.");
                if (!Files.ContainsKey($"Scripts/{b}.cs"))
                    throw new InvalidDataException($"'{node.Name}' requires Scripts/{b}.cs and class {b} : GameBehavior.");
            }
            foreach (var asset in new[] { node.Model, node.Sound, node.Texture })
                if (asset != null && !Files.ContainsKey(asset.Replace('\\', '/')))
                    throw new InvalidDataException($"Missing asset '{asset}' on '{node.Name}'. Use a relative Assets/ path.");
        }
        return doc;
    }

    public GameStep[] PlayTest()
    {
        if (!Files.TryGetValue(TestPath, out var bytes))
            throw new InvalidDataException($"Supply test steps or add {TestPath} to the project.");
        if (bytes.Length > 512 * 1024) throw new InvalidDataException($"{TestPath} exceeds 512 KiB.");
        try
        {
            var steps = JsonSerializer.Deserialize<GameStep[]>(ReadText(TestPath), JsonSerializerOptions.Web)
                ?? throw new InvalidDataException($"Supply an array of steps in {TestPath}.");
            GamePlayTest.Validate(steps);
            return steps;
        }
        catch (Exception error) when (error is JsonException or ArgumentException)
        {
            throw new InvalidDataException($"{TestPath}: {error.Message}", error);
        }
    }

    public VoxelWorld ReadWorld()
    {
        if (!Files.TryGetValue(WorldPath, out var contents)) throw new InvalidDataException($"Missing {WorldPath}.");
        using var stream = new MemoryStream(contents, false);
        var world = VoxelWorld.Load(stream);
        if (stream.Position != stream.Length) throw new InvalidDataException($"Unexpected trailing bytes in {WorldPath}.");
        return world;
    }

    public ProjectFiles Apply(FileEdit[]? edits, BlockEdit[]? blocks, PaletteEntry[]? palette = null)
    {
        int count = (edits?.Length ?? 0) + (blocks?.Length ?? 0);
        if (count > 256 || (count == 0 && palette == null))
            throw new ArgumentException("Supply a palette or 1..256 edits or block boxes in one request.");
        var files = new Dictionary<string, byte[]>(Files, StringComparer.Ordinal);
        foreach (var edit in edits ?? [])
        {
            if (edit == null) throw new ArgumentException("Empty file edit.");
            string path = edit.Path;
            ProjectPath.Validate(path);
            if (edit.Delete)
            {
                if (edit.Text != null || edit.Find != null || edit.Base64 != null || !files.Remove(path))
                    throw new ArgumentException($"Delete must name one existing file without replacement data: {path}");
                continue;
            }
            if (edit.Base64 != null)
            {
                if (edit.Text != null || edit.Find != null || !ProjectPath.IsAsset(path))
                    throw new ArgumentException("Base64 is only for replacing a binary asset.");
                files[path] = Convert.FromBase64String(edit.Base64);
                continue;
            }
            string text = edit.Text ?? throw new ArgumentException($"Supply text for {path}.");
            if (edit.Find is { } find)
            {
                if (!files.TryGetValue(path, out var bytes) || find.Length == 0)
                    throw new ArgumentException($"Find needs an existing file and nonempty text: {path}");
                string before = Utf8.GetString(bytes);
                int at = before.IndexOf(find, StringComparison.Ordinal);
                if (at < 0 || before.LastIndexOf(find, StringComparison.Ordinal) != at)
                    throw new InvalidDataException($"Expected exactly one match in {path}. Read the current text and include more context.");
                text = string.Concat(before.AsSpan(0, at), text, before.AsSpan(at + find.Length));
            }
            files[path] = Utf8.GetBytes(text);
        }
        if (blocks is { Length: > 0 } || palette != null)
        {
            blocks ??= [];
            if (palette != null && (palette.Length is < 1 or > 255 || palette.Any(m => m == null)))
                throw new ArgumentException("Supply 1..255 materials in order, starting at ID 1.");
            if (edits?.Any(e => e.Path == WorldPath) == true)
                throw new ArgumentException("Edit blocks or replace the world file in a single request.");
            if (blocks.Any(b => b == null) || blocks.Sum(b => (long)b.Volume()) > 262144)
                throw new ArgumentException("A request can edit at most 262144 blocks.");
            var materials = palette?.Select(p => p.Material()).ToArray();
            VoxelWorld world;
            if (Files.ContainsKey(WorldPath))
            {
                world = ReadWorld();
                if (materials != null) world.SetPalette(materials);
            }
            else world = new VoxelWorld(materials ?? throw new ArgumentException("Provide a palette to create Assets/World.dxv."));
            foreach (var box in blocks)
                for (int z = box.Z; z < box.Z + box.Depth; z++)
                    for (int y = box.Y; y < box.Y + box.Height; y++)
                        for (int x = box.X; x < box.X + box.Width; x++)
                            world[x, y, z] = box.Material;
            using var output = new MemoryStream();
            world.Save(output);
            files[WorldPath] = output.ToArray();
        }
        var result = new ProjectFiles(Name, files);
        if (edits?.Any(e => e.Path == WorldPath && !e.Delete) == true && files.ContainsKey(WorldPath))
            _ = result.ReadWorld();
        result.Validate();
        return result;
    }
}

internal static class ProjectPath
{
    public static bool IsFilm(string path) => path.StartsWith("Film/", StringComparison.Ordinal);
    public static bool IsAsset(string path) => path.StartsWith("Assets/", StringComparison.Ordinal) ||
        path.StartsWith("Film/Assets/", StringComparison.Ordinal);

    public static bool Identifier(string name) => name.Length is > 0 and <= 128 &&
        (char.IsLetter(name[0]) || name[0] == '_') && name.All(c => char.IsLetterOrDigit(c) || c == '_');

    private static bool Reserved(string name)
    {
        string stem = name.Split('.')[0].ToUpperInvariant();
        return stem is "CON" or "PRN" or "AUX" or "NUL" ||
            stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) ||
                stem.StartsWith("LPT", StringComparison.Ordinal)) && char.IsDigit(stem[3]);
    }

    public static string Project(string name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > 64 || !char.IsAsciiLetter(name[0]) ||
            !name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-') || Reserved(name))
            throw new ArgumentException("Use a project ID starting with a letter, up to 64 ASCII letters, digits, _ or -.");
        return name;
    }

    public static void Validate(string path)
    {
        if (path is ProjectFiles.ScenePath or ProjectFiles.TestPath) return;
        if (string.IsNullOrEmpty(path) || path.Length > 240 ||
            !(IsAsset(path) || path.EndsWith(".cs", StringComparison.Ordinal) &&
                (path.StartsWith("Scripts/", StringComparison.Ordinal) ||
                 path.StartsWith("Film/Scripts/", StringComparison.Ordinal))))
            throw new ArgumentException("Use scene.yaml, playtest.json, Scripts/*.cs, Assets/*, Film/Scripts/*.cs or Film/Assets/*.");
        var parts = path.Split('/');
        if (parts.Length > 12 || parts.Any(p => p.Length == 0 || p[0] is '.' or ' ' || p[^1] is '.' or ' ' ||
            Reserved(p) || !p.All(c => char.IsLetterOrDigit(c) || c is '.' or '_' or '-' or ' ')))
            throw new ArgumentException($"Nonportable project path '{path}'.");
    }
}
