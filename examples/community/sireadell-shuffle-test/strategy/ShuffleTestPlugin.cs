using Bytex.Core.Plugins;

namespace Sireadell.ShuffleTest;

/// <summary>Lets <c>--plugins</c> find this assembly. Strategies are created by type name, so nothing is registered.</summary>
public sealed class ShuffleTestPlugin : IPlugin
{
    public string Id => "sireadell.shuffle-test";

    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry)
    {
    }
}
