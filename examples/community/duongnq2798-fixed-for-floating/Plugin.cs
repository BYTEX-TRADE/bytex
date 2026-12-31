using Bytex.Core.Plugins;

namespace FixedForFloating;

/// <summary>Makes the assembly loadable with <c>--plugins</c>; the strategy itself is resolved by type name.</summary>
public sealed class Plugin : IPlugin
{
    public string Id => "community.fixed-for-floating";

    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry)
    {
    }
}
