using Bytex.Core.Plugins;

namespace Astrorehan.DominanceGamma;

/// <summary>Lets the Engine find <see cref="DominanceGammaStrategy"/> by its type name.</summary>
public sealed class DominanceGammaPlugin : IPlugin
{
    public string Id => "astrorehan.dominance-gamma";

    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry)
    {
    }
}
