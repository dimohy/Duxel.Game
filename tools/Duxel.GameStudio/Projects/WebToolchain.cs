namespace Duxel.GameStudio.Projects;

internal static partial class PlayerCompiler
{
    private sealed record WebToolchain(string Sdk)
    {
        public static async Task<WebToolchain> ResolveAsync(string parent, CancellationToken token)
        {
            if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DuxelWebAot")))
                throw new BuildFailure([], "Remove DuxelWebAot. Studio always publishes native browser WebAssembly.");
            // Probe with the same SDK defaults as the generated project. A
            // workspace may live under a repository that pins another SDK.
            var probe = ProjectIO.CreateTempSubdirectoryIn(parent, "web-sdk-");
            try
            {
                WriteBuildDefaults(probe.FullName);
                var result = await ChildProcess.RunAsync("dotnet", ["--version"], probe.FullName, 60, token);
                if (result.Code != 0) throw new BuildFailure([], result.Output);
                string sdk = result.Output.Trim();
                if (!sdk.StartsWith("11.", StringComparison.Ordinal))
                    throw new BuildFailure([], $"The web player requires the .NET 11 SDK with wasm-tools. Found {sdk}.");
                return new(sdk);
            }
            finally { await probe.DeleteWhenReleasedAsync(); }
        }
    }
}
