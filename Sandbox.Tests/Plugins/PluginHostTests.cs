using Sandbox.Plugins.Abstractions;
using Sandbox.Plugins.Hosting;

namespace Sandbox.Tests.Plugins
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
    }
}
