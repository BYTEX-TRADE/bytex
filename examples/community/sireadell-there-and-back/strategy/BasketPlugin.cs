using Bytex.Core.Plugins;

namespace Sireadell.ThereAndBack;

/// <summary>Makes the assembly loadable with <c>--plugins</c>; a run names the strategy by its type.</summary>
public sealed class BasketPlugin : IPlugin
{
    public string Id => "sireadell.there-and-back";

    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry)
    {
    }
}
