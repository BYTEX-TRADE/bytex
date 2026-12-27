using Bytex.Core.Plugins;

namespace Bytex.Community.FundingReversion;

/// <summary>Expose the strategy's typed config to the built-in bytex.importable provider.</summary>
public sealed class FundingReversionPlugin : IPlugin
{
    public string Id => "kifahiwul531-crypto.funding-reversion";

    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry)
    {
        // The host resolves the strategy by its full type name once this assembly is loaded.
    }
}
