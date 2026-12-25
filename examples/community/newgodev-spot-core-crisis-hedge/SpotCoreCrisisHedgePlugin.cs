using Bytex.Core.Plugins;

namespace Newgodev.Strategies.SpotCoreCrisisHedge;

/// <summary>
/// Registers the SpotCoreCrisisHedge assembly as a loadable BYTEX strategy plugin.
/// </summary>
public sealed class SpotCoreCrisisHedgePlugin : IPlugin
{
    public string Id => "newgodev.spot-core-crisis-hedge";

    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry)
    {
    }
}
