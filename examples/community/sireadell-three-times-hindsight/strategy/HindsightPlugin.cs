using Bytex.Core.Plugins;

namespace Sireadell.ThreeTimesHindsight;

/// <summary>Makes the assembly loadable with <c>--plugins</c>; a run names the strategy by its type.</summary>
public sealed class HindsightPlugin : IPlugin
{
    public string Id => "sireadell.three-times-hindsight";

    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry)
    {
    }
}
