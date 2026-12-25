using Bytex.Core.Plugins;

namespace Newgodev.Strategies.FundingCarryRegime;

/// <summary>
/// Registers the FundingCarryRegime assembly as a loadable BYTEX strategy plugin.
/// </summary>
public sealed class FundingCarryRegimePlugin : IPlugin
{
    public string Id => "newgodev.funding-carry-regime";

    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry)
    {
    }
}
