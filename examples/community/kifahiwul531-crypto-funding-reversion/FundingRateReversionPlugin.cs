using Bytex.Core.Plugins;

namespace Kifahiwul531.FundingRateReversion;

/// <summary>
/// Exposes <see cref="FundingRateReversion"/> when this assembly is loaded via <c>bytex --plugins</c>.
/// </summary>
public sealed class FundingRateReversionPlugin : IPlugin
{
    public string Id => "kifahiwul531-crypto.funding-rate-reversion";

    public string Version => typeof(FundingRateReversionPlugin).Assembly.GetName().Version?.ToString() ?? "1.0.0";

    public void Register(IPluginRegistry registry)
    {
    }
}
