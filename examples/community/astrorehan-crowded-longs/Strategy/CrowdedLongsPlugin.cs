using Bytex.Core.Plugins;

namespace Astrorehan.CrowdedLongs;

/// <summary>Lets the Engine find <see cref="CrowdedLongsStrategy"/> by its type name.</summary>
public sealed class CrowdedLongsPlugin : IPlugin
{
    public string Id => "astrorehan.crowded-longs";

    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry)
    {
    }
}
