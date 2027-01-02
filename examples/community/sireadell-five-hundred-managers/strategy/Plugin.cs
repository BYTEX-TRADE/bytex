using Bytex.Core.Plugins;

namespace Sireadell.FiveHundredManagers;

/// <summary>Makes the assembly loadable with <c>--plugins</c>; a run names the strategy by its type.</summary>
public sealed class Plugin : IPlugin
{
    public string Id => "sireadell.five-hundred-managers";

    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry)
    {
    }
}
