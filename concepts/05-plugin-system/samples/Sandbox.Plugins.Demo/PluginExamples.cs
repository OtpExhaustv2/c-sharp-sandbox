using System.Runtime.CompilerServices;
using Sandbox.Plugins.Hosting;

namespace Sandbox.Plugins.Demo
{
    /// <summary>
    /// Loads the sample plugin assembly into an isolated, collectible context, runs each
    /// non-throwing plugin, then unloads and confirms the context was actually collected.
    /// </summary>
    public static class PluginExamples
    {
        public static void Run()
        {
            var loaded = LoadAndRun();

            // Force collection from a frame holding no plugin references, then report.
            for (var i = 0; i < 10 && !loaded.IsUnloaded; i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }

            Console.WriteLine($"unloaded: {loaded.IsUnloaded}");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static LoadedPlugin LoadAndRun()
        {
            var path = Path.Combine(AppContext.BaseDirectory, "plugins",
                "Sandbox.Plugins.SampleGreeter.dll");

            var host = new PluginHost();
            var loaded = host.Load(path);

            foreach (var plugin in loaded.Plugins.Where(p => p.Name != "boom"))
                Console.WriteLine($"{plugin.Name}: {loaded.Execute(plugin, "World")}");

            loaded.Unload();
            return loaded;
        }
    }
}
