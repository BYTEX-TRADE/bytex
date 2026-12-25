using Bytex.Core.Plugins;

namespace Winwinya.Strategies;

/// <summary>
/// Makes the strategy discoverable when this assembly is loaded as a plugin.
/// The strategy is referenced by type name through the built-in importable provider.
/// </summary>
public sealed class LiquiditySweepIfvgPlugin : IPlugin
{
    public string Id => "winwinya.liquidity-sweep-ifvg";

    public string Version => typeof(LiquiditySweepIfvgPlugin).Assembly.GetName().Version?.ToString() ?? "0";

    public void Register(IPluginRegistry registry)
    {
    }
}
