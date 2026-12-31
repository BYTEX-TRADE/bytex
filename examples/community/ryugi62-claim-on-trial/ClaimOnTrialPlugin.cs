using Bytex.Core.Plugins;

namespace Ryugi62.ClaimOnTrial;

/// <summary>Makes the assembly loadable with <c>--plugins</c>. The strategy is referenced by type name.</summary>
public sealed class ClaimOnTrialPlugin : IPlugin
{
    public string Id => "ryugi62.claim-on-trial";

    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry)
    {
    }
}
