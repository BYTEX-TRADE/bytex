using Bytex.Core.Plugins;

namespace Babyhex7.LiquidityGatedBookPressure;

/// <summary>
/// Makes <see cref="LiquidityGatedBookPressure"/> discoverable when this assembly is loaded with --plugins. The
/// strategy is referenced by type name through the built-in importable provider.
/// </summary>
public sealed class LiquidityGatedBookPressurePlugin : IPlugin
{
    public string Id => "community.babyhex7.liquidity-gated-book-pressure";

    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry)
    {
    }
}
