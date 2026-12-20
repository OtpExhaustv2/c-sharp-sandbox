using Sandbox.Plugins.Abstractions;
using Sandbox.Plugins.Hosting;

namespace Sandbox.Plugins.Tests
{
    [TestClass]
    public class PluginHostTests
    {
        private static string SamplePluginPath =>
            Path.Combine(AppContext.BaseDirectory, "plugins", "Sandbox.Plugins.SampleGreeter.dll");

        [TestMethod]
        public void Load_DiscoversAndRunsGreeter()
        {
            var host = new PluginHost();
            var loaded = host.Load(SamplePluginPath);

            var greeter = loaded.Plugins.Single(p => p.Name == "greeter");
            Assert.AreEqual("Hello, World!", greeter.Execute("World"));
        }

        [TestMethod]
        public void Load_DiscoversAllPlugins()
        {
            var host = new PluginHost();
            var loaded = host.Load(SamplePluginPath);

            var names = loaded.Plugins.Select(p => p.Name).ToHashSet();
            Assert.IsTrue(names.IsSupersetOf(new[] { "greeter", "reverse", "boom" }));
        }

        [TestMethod]
        public void DiscoveredPlugin_IsHostIPlugin()
        {
            // Proves the contract-assembly fallback worked: a wrong-ALC load would have made
            // the plugin's IPlugin a different type and discovery's cast would have thrown.
            var host = new PluginHost();
            var loaded = host.Load(SamplePluginPath);

            Assert.IsInstanceOfType<IPlugin>(loaded.Plugins.First());
        }

        [TestMethod]
        public void Execute_ThrowingPlugin_SurfacesPluginException()
        {
            var host = new PluginHost();
            var loaded = host.Load(SamplePluginPath);
            var boom = loaded.Plugins.Single(p => p.Name == "boom");

            var ex = Assert.ThrowsExactly<PluginException>(() => loaded.Execute(boom, "x"));
            Assert.AreEqual("boom", ex.PluginName);
        }

        [TestMethod]
        public void Unload_CollectsTheAssembly()
        {
            var loaded = LoadRunUnload();

            // Poll for collection AFTER the load/run frame returned, so no stack temporary
            // from it pins the collectible context.
            for (var i = 0; i < 10 && !loaded.IsUnloaded; i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }

            Assert.IsTrue(loaded.IsUnloaded, "the plugin's load context should be collected after Unload");
        }

        [System.Runtime.CompilerServices.MethodImpl(
            System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static LoadedPlugin LoadRunUnload()
        {
            var host = new PluginHost();
            var loaded = host.Load(SamplePluginPath);

            // Exercise a plugin, then unload. The IPlugin temporary lives only in this frame.
            _ = loaded.Execute(loaded.Plugins.Single(p => p.Name == "greeter"), "X");
            loaded.Unload();

            return loaded;
        }
    }
}
