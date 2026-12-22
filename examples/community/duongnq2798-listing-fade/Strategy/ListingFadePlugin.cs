using Bytex.Core.Plugins;

namespace ListingFade;

/// <summary>Makes the assembly loadable with <c>--plugins</c>; the strategy itself is created by the built-in importable provider.</summary>
public sealed class ListingFadePlugin : IPlugin
{
    public string Id => "duongnq2798.listing-fade";

    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry)
    {
    }
}
