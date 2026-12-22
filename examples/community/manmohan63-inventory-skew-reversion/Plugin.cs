using Bytex.Core.Plugins;

namespace Bytex.Community.Manmohan63;

/// <summary>
/// Exposes the Inventory-Skew Volatility-Scaled Mean-Reversion strategy to the BYTEX plugin loader.
/// </summary>
public sealed class InventorySkewPlugin : IPlugin
{
    public string Id => "manmohan63.inventory-skew-reversion";

    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry)
    {
    }
}
