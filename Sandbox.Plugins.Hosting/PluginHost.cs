using System.Reflection;
using System.Runtime.CompilerServices;
using Sandbox.Plugins.Abstractions;

namespace Sandbox.Plugins.Hosting
{
    /// <summary>Loads plugin assemblies into isolated, unloadable contexts.</summary>
    public sealed class PluginHost
    {
        /// <summary>
        /// Loads the assembly at <paramref name="assemblyPath"/> into its own collectible
        /// context and instantiates every discoverable <see cref="IPlugin"/>.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public LoadedPlugin Load(string assemblyPath)
        {
            var context = new PluginLoadContext(assemblyPath);
            var assembly = context.LoadFromAssemblyPath(assemblyPath);

            var plugins = new List<IPlugin>();
            foreach (var type in GetLoadableTypes(assembly))
            {
                if (!type.IsAbstract
                    && typeof(IPlugin).IsAssignableFrom(type)
                    && type.GetConstructor(Type.EmptyTypes) is not null)
                {
                    plugins.Add((IPlugin)Activator.CreateInstance(type)!);
                }
            }

            return new LoadedPlugin(context, plugins);
        }

        // GetTypes() throws if any single type fails to load; fall back to the types that
        // did load so one bad type doesn't abort discovery of the rest.
        private static IEnumerable<Type> GetLoadableTypes(Assembly assembly)
        {
            try
            {
                return assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException ex)
            {
                return ex.Types.Where(t => t is not null)!;
            }
        }
    }

    /// <summary>A loaded plugin assembly: its discovered plugins, a guarded call path,
    /// and the ability to unload the underlying context.</summary>
    public sealed class LoadedPlugin
    {
        private PluginLoadContext? _context;        // strong ref, released on Unload
        private readonly WeakReference _contextWeakRef;
        private IReadOnlyList<IPlugin> _plugins;

        internal LoadedPlugin(PluginLoadContext context, IReadOnlyList<IPlugin> plugins)
        {
            _context = context;
            _contextWeakRef = new WeakReference(context);
            _plugins = plugins;
        }

        /// <summary>The discovered plugin instances. Becomes empty after <see cref="Unload"/>.</summary>
        public IReadOnlyList<IPlugin> Plugins => _plugins;

        /// <summary>True once the underlying load context has been collected.</summary>
        public bool IsUnloaded => !_contextWeakRef.IsAlive;

        /// <summary>Runs a plugin's Execute, isolating any failure as a PluginException.</summary>
        public string Execute(IPlugin plugin, string input)
        {
            try
            {
                return plugin.Execute(input);
            }
            catch (Exception ex)
            {
                throw new PluginException(plugin.Name, ex);
            }
        }

        /// <summary>
        /// Unloads the plugin's context and proves collection. Runs in a non-inlined method
        /// so no JIT-hoisted local keeps the context alive.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public void Unload()
        {
            _plugins = Array.Empty<IPlugin>();   // release plugin instances
            _context?.Unload();                  // request unload (idempotent: no-op if already unloaded)
            _context = null;                     // drop the last strong ref

            for (var i = 0; i < 10 && _contextWeakRef.IsAlive; i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
        }
    }
}
