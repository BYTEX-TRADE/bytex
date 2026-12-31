using Bytex.Core.Plugins;

namespace TakerFlowRotation;

/// <summary>Makes the assembly loadable with <c>--plugins</c>; the strategy itself is named by its type.</summary>
public sealed class TakerFlowPlugin : IPlugin
{
    public string Id => "community.taker-flow-rotation";

    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry)
    {
    }
}
