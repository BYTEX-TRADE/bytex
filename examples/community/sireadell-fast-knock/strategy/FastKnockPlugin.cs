using Bytex.Core.Plugins;

namespace Sireadell.FastKnock;

/// <summary>Makes the assembly loadable with <c>--plugins</c>; a run names the strategy by its type.</summary>
public sealed class FastKnockPlugin : IPlugin
{
    public string Id => "sireadell.fast-knock";

    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry)
    {
    }
}
