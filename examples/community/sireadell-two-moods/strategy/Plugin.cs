using Bytex.Core.Plugins;

namespace Sireadell.TwoMoods;

/// <summary>Makes the assembly loadable with <c>--plugins</c>; a run names the strategy by its type.</summary>
public sealed class Plugin : IPlugin
{
    public string Id => "sireadell.two-moods";

    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry)
    {
    }
}
