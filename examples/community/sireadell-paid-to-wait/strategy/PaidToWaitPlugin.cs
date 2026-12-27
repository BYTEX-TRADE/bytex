using Bytex.Core.Plugins;

namespace Sireadell.PaidToWait;

/// <summary>Makes the assembly loadable with <c>--plugins</c>; a run names the strategy by its type.</summary>
public sealed class PaidToWaitPlugin : IPlugin
{
    public string Id => "sireadell.paid-to-wait";

    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry)
    {
    }
}
