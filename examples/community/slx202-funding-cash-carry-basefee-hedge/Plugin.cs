using Bytex.Core.Plugins;

namespace Slx202.FundingCarry;

/// <summary>The built-in bytex.importable provider constructs the strategy from the payload.</summary>
public sealed class Plugin : IPlugin
{
    public string Id => "slx202.funding-cash-carry-basefee-hedge";

    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry)
    {
    }
}
