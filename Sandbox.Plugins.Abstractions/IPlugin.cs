namespace Sandbox.Plugins.Abstractions
{
    /// <summary>A unit of host-discoverable, host-invocable behavior.</summary>
    public interface IPlugin
    {
        /// <summary>Stable identifier used to select the plugin.</summary>
        string Name { get; }

        /// <summary>Runs the plugin against an input string and returns its output.</summary>
        string Execute(string input);
    }
}
