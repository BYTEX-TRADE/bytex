using Bytex.Core.Plugins;

namespace Bytex.Community.FundingShockReversal;

public sealed class FundingShockReversalPlugin : IPlugin
{
    public string Id => "community.funding-shock-reversal";

    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry)
    {
        // Loading this assembly exposes the strategy to bytex.importable.
    }
}
