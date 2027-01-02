using Bytex.Core.Plugins;

namespace Sireadell.ClosedOnSunday;

/// <summary>Makes the assembly loadable with <c>--plugins</c>; a run names the strategy by its type.</summary>
public sealed class ClosedOnSundayPlugin : IPlugin
{
    public string Id => "sireadell.closed-on-sunday";

    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry)
    {
    }
}
