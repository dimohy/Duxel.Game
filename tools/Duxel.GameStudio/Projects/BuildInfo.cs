using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using Duxel.Core;
using Duxel.Game;
using Duxel.Game.Content;

namespace Duxel.GameStudio.Projects;

// Inspect the file, not a same-named assembly already loaded in the Studio process.
internal sealed record EngineAssembly(string Name, string Version, string? Commit, bool? Modified, string Sha256)
{
    public static EngineAssembly Read(string path)
    {
        using var file = File.OpenRead(path);
        using var pe = new PEReader(file, PEStreamOptions.LeaveOpen);
        var reader = pe.GetMetadataReader();
        var assembly = reader.GetAssemblyDefinition();
        string? info = null, state = null;
        foreach (var handle in assembly.GetCustomAttributes())
        {
            var attribute = reader.GetCustomAttribute(handle);
            if (attribute.Constructor.Kind != HandleKind.MemberReference) continue;
            var type = reader.GetMemberReference((MemberReferenceHandle)attribute.Constructor).Parent;
            if (type.Kind != HandleKind.TypeReference) continue;
            var reference = reader.GetTypeReference((TypeReferenceHandle)type);
            if (!reader.StringComparer.Equals(reference.Namespace, "System.Reflection")) continue;
            var blob = reader.GetBlobReader(attribute.Value);
            if (reader.StringComparer.Equals(reference.Name, "AssemblyInformationalVersionAttribute") && blob.ReadUInt16() == 1)
                info = blob.ReadSerializedString();
            else if (reader.StringComparer.Equals(reference.Name, "AssemblyMetadataAttribute") &&
                blob.ReadUInt16() == 1 && blob.ReadSerializedString() == "DuxelSourceState")
                state = blob.ReadSerializedString();
        }
        // The SDK can append the enclosing repository's hash when building an archive.
        // Older packages have an informational version but no working tree metadata.
        var parts = (info ?? assembly.Version.ToString(3)).Split('+', 2);
        string? id = parts.Length == 2 ? parts[1].Split('.')[^1] : null;
        if (state == "unknown" || id?.Length is not (40 or 64) || !id.All(char.IsAsciiHexDigit)) id = null;
        var name = reader.GetString(assembly.Name);
        file.Position = 0;
        return new(name, parts[0], id, state switch { "modified" => true, "clean" => false, _ => null },
            Convert.ToHexStringLower(SHA256.HashData(file)));
    }

    internal string Label() => $"{Version}@{Commit?[..8] ?? "unknown"}{(Modified == true ? "*" : Modified == null ? "?" : "")}";
}

internal sealed record StudioBuild(EngineAssembly Studio, EngineAssembly Game, EngineAssembly Content,
    EngineAssembly Duxel, string RuntimePackageVersion);

internal sealed record PlayerEngine(EngineAssembly Game, EngineAssembly Duxel);
internal sealed record BuildInfo(StudioBuild Host, PlayerEngine Player, string OutputSha256)
{
    internal string Summary() => $"Studio {Host.Studio.Label()}   Game {Player.Game.Label()}   Duxel {Player.Duxel.Label()}";
}

internal static partial class PlayerCompiler
{
    // A single snapshot serves the editor, CLI, MCP and cache key for this process.
    public static StudioBuild HostBuild => Installed.Value;
    private static readonly Lazy<StudioBuild> Installed = new(ReadInstalled);

    private static StudioBuild ReadInstalled() => new(
        EngineAssembly.Read(Tool.Location), EngineAssembly.Read(typeof(GameScene).Assembly.Location),
        EngineAssembly.Read(typeof(GameScript).Assembly.Location), EngineAssembly.Read(typeof(UiOffscreenSurface).Assembly.Location),
        RuntimeVersion);

    private static PlayerEngine ReadPlayerInputs(string dir, string output, bool managed)
    {
        // NativeAOT and browser builds have no loose engine DLLs after publishing.
        var paths = File.ReadAllLines(Path.Join(dir, "obj", "duxel-inputs.txt"));
        EngineAssembly Read(string name)
        {
            var file = name + ".dll";
            var path = paths.SingleOrDefault(p => Path.GetFileName(p) == file)
                ?? throw new InvalidDataException($"No compiler input recorded for {file}.");
            var input = EngineAssembly.Read(path);
            if (input.Name != name || managed && input.Sha256 != Hash(Path.Combine(output, file)))
                throw new InvalidDataException($"Player output differs from the build input for {file}.");
            return input;
        }
        var game = Read("Duxel.Game");
        if (game != HostBuild.Game) throw new InvalidDataException("The player and Studio used different Duxel.Game files.");
        return new(game, Read("Duxel.Core"));
    }
}
