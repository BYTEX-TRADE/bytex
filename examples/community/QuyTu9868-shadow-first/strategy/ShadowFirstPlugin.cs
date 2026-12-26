using Bytex.Core.Plugins;

namespace Community.ShadowFirst;

/// <summary>Lets a host load this assembly with --plugins and refer to the strategy by type name.</summary>
public sealed class ShadowFirstPlugin : IPlugin
{
    public string Id => "community.shadow-first";

    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry)
    {
    }
}
