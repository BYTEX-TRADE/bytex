using Bytex.Core.Plugins;

namespace Newgodev.Strategies.TrendQualityVolParity;

/// <summary>
/// Registers the TrendQualityVolParity assembly as a loadable BYTEX strategy plugin.
/// </summary>
public sealed class TrendQualityVolParityPlugin : IPlugin
{
    public string Id => "newgodev.trend-quality-vol-parity";

    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry)
    {
    }
}
