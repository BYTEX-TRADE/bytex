using Bytex.Core.Plugins;

namespace PerpFundingTrend.Strategy;

/// <summary>
/// Exposes <see cref="PerpFundingTrendStrategy"/> to BYTEX's built-in <c>bytex.importable</c> strategy provider.
/// </summary>
public sealed class PerpFundingTrendPlugin : IPlugin
{
    public string Id => "community.saiyidinafadhailamal.perp-funding-trend";

    public string Version => typeof(PerpFundingTrendPlugin).Assembly.GetName().Version?.ToString() ?? "1.0.0";

    public void Register(IPluginRegistry registry)
    {
    }
}
