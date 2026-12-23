using Bytex.Core.Plugins;

namespace Abstradeapi.AlgoGuard;

/// <summary>Makes the assembly loadable with <c>--plugins</c>. The strategy is referenced by type name.</summary>
public sealed class AlgoGuardPlugin : IPlugin
{
    public string Id => "abstradeapi.algo-guard";

    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry)
    {
    }
}
