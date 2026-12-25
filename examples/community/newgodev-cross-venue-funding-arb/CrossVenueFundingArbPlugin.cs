using Bytex.Core.Plugins;

namespace Newgodev.Strategies.CrossVenueFundingArb;

/// <summary>
/// Registers the CrossVenueFundingArb assembly as a loadable BYTEX strategy plugin.
/// </summary>
public sealed class CrossVenueFundingArbPlugin : IPlugin
{
    public string Id => "newgodev.cross-venue-funding-arb";

    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry)
    {
    }
}
