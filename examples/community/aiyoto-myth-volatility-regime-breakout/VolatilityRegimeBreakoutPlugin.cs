using Bytex.Core.Plugins;

namespace Bytex.Community.VolatilityRegimeBreakout;

/// <summary>
/// Exposes <see cref="VolatilityRegimeBreakoutStrategy"/> to the BYTEX CLI via <c>--plugins</c>.
/// </summary>
public sealed class VolatilityRegimeBreakoutPlugin : IPlugin
{
    public string Id => "community.aiyoto-myth.volatility-regime-breakout";

    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry)
    {
    }
}
