using Bytex.Core.Plugins;

namespace Xh1994.FundingRegimeCarry;

/// <summary>
/// Exposes <see cref="FundingRegimeCarryStrategy"/> to the Bytex plugin loader.
/// </summary>
public sealed class FundingRegimeCarryPlugin : IPlugin
{
    public string Id => "xh1994.funding-regime-carry";

    public string Version => typeof(FundingRegimeCarryPlugin).Assembly.GetName().Version?.ToString() ?? "1.0.0";

    public void Register(IPluginRegistry registry)
    {
    }
}
