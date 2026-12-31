using Bytex.Core.Plugins;

namespace Sireadell.Clocks168;

/// <summary>Makes the assembly loadable with <c>--plugins</c>; a run names the strategy by its type.</summary>
public sealed class ClocksPlugin : IPlugin
{
    public string Id => "sireadell.168-clocks";

    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry)
    {
    }
}
