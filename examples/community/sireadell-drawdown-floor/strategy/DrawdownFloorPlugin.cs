using Bytex.Core.Plugins;

namespace Sireadell.DrawdownFloor;

/// <summary>Makes the assembly loadable with <c>--plugins</c>; a run names the strategy by its type.</summary>
public sealed class DrawdownFloorPlugin : IPlugin
{
    public string Id => "sireadell.drawdown-floor";

    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry)
    {
    }
}
