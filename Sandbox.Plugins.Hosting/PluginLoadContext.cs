using System.Reflection;
using System.Runtime.Loader;
using Sandbox.Plugins.Abstractions;

namespace Sandbox.Plugins.Hosting
{
    /// <summary>
    /// A collectible load context for one plugin. Resolves the plugin's own dependencies
    /// from its deps.json, but defers the shared contract assembly to the host's copy so
    /// <see cref="IPlugin"/> keeps a single type identity across the boundary.
    /// </summary>
    public sealed class PluginLoadContext : AssemblyLoadContext
    {
        private readonly AssemblyDependencyResolver _resolver;

        public PluginLoadContext(string pluginPath)
            : base(isCollectible: true)
            => _resolver = new AssemblyDependencyResolver(pluginPath);

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            // Returning null defers to the default context. Do that for the contract so the
            // plugin's IPlugin is the SAME type as the host's (otherwise casts would fail).
            if (assemblyName.Name == typeof(IPlugin).Assembly.GetName().Name)
                return null;

            var path = _resolver.ResolveAssemblyToPath(assemblyName);
            return path is null ? null : LoadFromAssemblyPath(path);
        }
    }
}
