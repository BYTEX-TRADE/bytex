using Bytex.Core.Plugins;

namespace XyzyraiPerpDualRegime;

/// <summary>
/// Plugin manifest exposing the <see cref="PerpDualRegimeTrend"/> perpetual trend strategy.
/// </summary>
public sealed class PerpDualRegimePlugin : IPlugin
{
    public string Id => "xyzyrai.perp_dual_regime_trend";

    public string Version => typeof(PerpDualRegimePlugin).Assembly.GetName().Version?.ToString() ?? "1.0.0";

    public void Register(IPluginRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
    }
}
