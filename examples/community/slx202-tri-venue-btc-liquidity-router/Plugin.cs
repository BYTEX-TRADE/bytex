using Bytex.Core.Plugins;

namespace Slx202.TriVenue;

/// <summary>The built-in bytex.importable provider constructs the strategy from the payload.</summary>
public sealed class Plugin : IPlugin
{
    public string Id => "slx202.tri-venue-btc-liquidity-router";

    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry)
    {
    }
}
