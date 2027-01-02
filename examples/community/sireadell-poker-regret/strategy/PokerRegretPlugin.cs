using Bytex.Core.Plugins;

namespace Sireadell.PokerRegret;

/// <summary>Makes the assembly loadable with <c>--plugins</c>; a run names the strategy by its type.</summary>
public sealed class PokerRegretPlugin : IPlugin
{
    public string Id => "sireadell.poker-regret";

    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry)
    {
    }
}
