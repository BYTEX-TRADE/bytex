using Bytex.Core.Plugins;

namespace Sireadell.BaselTrafficLight;

/// <summary>Makes the assembly loadable with <c>--plugins</c>; a run names the strategy by its type.</summary>
public sealed class BaselTrafficLightPlugin : IPlugin
{
    public string Id => "sireadell.basel-traffic-light";

    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry)
    {
    }
}
