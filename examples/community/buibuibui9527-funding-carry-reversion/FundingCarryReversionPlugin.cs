using Bytex.Core.Plugins;

namespace Bytex.Community.FundingCarryReversion;

/// <summary>
/// Exposes <see cref="FundingCarryReversionStrategy"/> to the BYTEX CLI when loaded via <c>--plugins</c>.
/// </summary>
public sealed class FundingCarryReversionPlugin : IPlugin
{
    public string Id => "bytex.community.buibuibui9527.funding-carry-reversion";

    public string Version => typeof(FundingCarryReversionPlugin).Assembly.GetName().Version?.ToString() ?? "1.0.0";

    public void Register(IPluginRegistry registry)
    {
    }
}
