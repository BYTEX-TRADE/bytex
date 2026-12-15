using Bytex.Core.Plugins;

namespace Driftwork.Strategies;

/// <summary>
/// Registers <see cref="IchimokuDonchianBreakout"/> when loaded via <c>--plugins</c>.
/// </summary>
public sealed class IchimokuBreakoutPlugin : IPlugin
{
    public string Id => "driftwork.ichimoku_donchian_breakout";

    public string Version => typeof(IchimokuBreakoutPlugin).Assembly.GetName().Version?.ToString() ?? "1.0.0";

    public void Register(IPluginRegistry registry)
    {
    }
}
