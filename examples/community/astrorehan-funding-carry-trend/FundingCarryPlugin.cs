using Bytex.Core.Plugins;

namespace Astrorehan.FundingCarry;

public sealed class FundingCarryPlugin : IPlugin
{
    public string Id => "astrorehan.funding-carry-trend";

    public string Version => typeof(FundingCarryPlugin).Assembly.GetName().Version!.ToString();

    public void Register(IPluginRegistry registry)
    {
        // The built-in bytex.importable provider resolves FundingCarryTrend by name.
    }
}
