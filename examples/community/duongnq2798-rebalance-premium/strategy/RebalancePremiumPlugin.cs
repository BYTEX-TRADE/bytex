using Bytex.Core.Plugins;

namespace RebalancePremium;

/// <summary>Makes the assembly loadable with <c>--plugins</c>; the run names the strategy by its type.</summary>
public sealed class RebalancePremiumPlugin : IPlugin
{
    public string Id => "duongnq2798.rebalance-premium";

    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry)
    {
    }
}
