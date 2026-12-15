using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;

namespace Duxel.Game.Server;

/// <summary>One explicitly registered game factory per trusted server module.</summary>
public static class ServerGameModule
{
    /// <summary>
    /// Call from a module initializer. Returns false when the assembly is linked directly
    /// into a test or migration tool rather than loaded by a game host.
    /// </summary>
    public static bool Register<TGame>(Func<TGame> create) where TGame : class, IServerGame
    {
        ArgumentNullException.ThrowIfNull(create);
        var assembly = typeof(TGame).Assembly;
        if (AssemblyLoadContext.GetLoadContext(assembly) is not ModuleContext context) return false;
        context.Register(assembly, create);
        return true;
    }

    /// <summary>Load a trusted game with its own dependencies and the host's server contract.</summary>
    public static IServerGame Load(string moduleFile)
    {
        var file = Path.GetFullPath(moduleFile);
        var context = new ModuleContext(file);
        return context.Open(file);
    }

    private sealed class ModuleContext(string file) : AssemblyLoadContext
    {
        private readonly AssemblyDependencyResolver _resolver = new(file);
        private Func<IServerGame>? _factory;
        private Assembly? _entry;

        public IServerGame Open(string path)
        {
            _entry = LoadFromAssemblyPath(path);
            RuntimeHelpers.RunModuleConstructor(_entry.ManifestModule.ModuleHandle);
            if (_factory is null)
                throw new InvalidOperationException($"The module '{Path.GetFileName(path)}' must register a factory with ServerGameModule.Register in a module initializer.");
            return _factory() ?? throw new InvalidOperationException("The game module returned no game.");
        }

        public void Register(Assembly assembly, Func<IServerGame> create)
        {
            if (assembly != _entry) throw new InvalidOperationException("Only the entry module can register a game.");
            if (Interlocked.CompareExchange(ref _factory, create, null) is not null)
                throw new InvalidOperationException("A module must register exactly one game.");
        }

        protected override Assembly? Load(AssemblyName name)
        {
            if (name.Name == typeof(IServerGame).Assembly.GetName().Name) return typeof(IServerGame).Assembly;
            var path = _resolver.ResolveAssemblyToPath(name);
            return path == null ? null : LoadFromAssemblyPath(path);
        }
        protected override nint LoadUnmanagedDll(string name)
        {
            var path = _resolver.ResolveUnmanagedDllToPath(name);
            return path == null ? 0 : LoadUnmanagedDllFromPath(path);
        }
    }
}
