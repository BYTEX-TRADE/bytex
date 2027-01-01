using Bytex.Core.Plugins;

namespace Astrorehan.ThinBook;

/// <summary>Lets the Engine find <see cref="ThinBookStrategy"/> by its type name.</summary>
public sealed class ThinBookPlugin : IPlugin
{
    public string Id => "astrorehan.thin-book";

    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry)
    {
    }
}
