using Bytex.Core.Plugins;

namespace Astrorehan.HardToHedge;

/// <summary>Lets the Engine find <see cref="HardToHedgeStrategy"/> by its type name.</summary>
public sealed class HardToHedgePlugin : IPlugin
{
    public string Id => "astrorehan.hard-to-hedge";

    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry)
    {
    }
}
