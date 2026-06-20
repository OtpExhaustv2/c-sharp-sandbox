using Sandbox.Plugins.Abstractions;

namespace Sandbox.Plugins.SampleGreeter
{
    public sealed class ReversePlugin : IPlugin
    {
        public string Name => "reverse";
        public string Execute(string input) => new string(input.Reverse().ToArray());
    }
}
