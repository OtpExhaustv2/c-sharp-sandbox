using Sandbox.Plugins.Abstractions;

namespace Sandbox.Plugins.SampleGreeter
{
    public sealed class ThrowingPlugin : IPlugin
    {
        public string Name => "boom";
        public string Execute(string input) => throw new InvalidOperationException("boom");
    }
}
