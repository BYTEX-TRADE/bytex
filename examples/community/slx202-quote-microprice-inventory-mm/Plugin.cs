using Bytex.Core.Plugins;

namespace Slx202.QuoteMaker;

/// <summary>The built-in bytex.importable provider constructs the strategy from the payload.</summary>
public sealed class Plugin : IPlugin
{
    public string Id => "slx202.quote-microprice-inventory-mm";

    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry)
    {
    }
}
