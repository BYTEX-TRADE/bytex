using Bytex.Core.Plugins;

namespace Slx202.TwapParity;

/// <summary>The built-in bytex.importable provider constructs the strategy from the payload.</summary>
public sealed class Plugin : IPlugin
{
    public string Id => "slx202.twap-risk-parity-rebalancer";

    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry)
    {
    }
}
