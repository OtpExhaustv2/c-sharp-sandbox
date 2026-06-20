namespace Sandbox.Plugins.Hosting
{
    /// <summary>Wraps a failure thrown by a plugin so it is attributable and isolated.</summary>
    public sealed class PluginException : Exception
    {
        public string PluginName { get; }

        public PluginException(string pluginName, Exception inner)
            : base($"Plugin '{pluginName}' threw during Execute.", inner)
            => PluginName = pluginName;
    }
}
