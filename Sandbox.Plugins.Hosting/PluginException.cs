namespace Sandbox.Plugins.Hosting
{
    /// <summary>Wraps a failure thrown by a plugin so it is attributable and isolated.</summary>
    public sealed class PluginException(string pluginName, Exception inner)
        : Exception($"Plugin '{pluginName}' threw during Execute.", inner)
    {
        public string PluginName { get; } = pluginName;
    }
}
