using Bytex.Core.Plugins;

namespace Bytex.Community.DonchianAtrRegime;

/// <summary>
/// Registers the Donchian-ATR Regime Breakout community strategy plugin.
/// </summary>
public sealed class DonchianAtrRegimePlugin : IPlugin
{
    public string Id => "ontechnologyco.donchian-atr-regime";

    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry)
    {
    }
}
