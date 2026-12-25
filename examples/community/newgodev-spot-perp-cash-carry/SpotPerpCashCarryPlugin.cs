using Bytex.Core.Plugins;

namespace Newgodev.Strategies.SpotPerpCashCarry;

/// <summary>
/// Registers the SpotPerpCashCarry assembly as a loadable BYTEX strategy plugin.
/// </summary>
public sealed class SpotPerpCashCarryPlugin : IPlugin
{
    public string Id => "newgodev.spot-perp-cash-carry";

    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry)
    {
    }
}
