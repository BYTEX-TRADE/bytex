using Bytex.Core.Plugins;

namespace Newgodev.Strategies.FundingDispersionCarry;

/// <summary>
/// Registers the FundingDispersionCarry assembly as a loadable BYTEX strategy plugin.
/// </summary>
public sealed class FundingDispersionPlugin : IPlugin
{
    public string Id => "newgodev.perp-funding-dispersion-carry";

    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry)
    {
    }
}
