using Sandbox.Plugins.Abstractions;

namespace Sandbox.Plugins.SampleGreeter
{
    public sealed class GreeterPlugin : IPlugin
    {
        public string Name => "greeter";
        public string Execute(string input) => $"Hello, {input}!";
    }
}
