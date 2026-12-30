using Bytex.Core.Plugins;

namespace Renxlice.VpinKellyGuard;

/// <summary>
/// Registers the assembly as a BYTEX plugin so <see cref="VpinKellyGuardStrategy"/> is discoverable
/// via the built-in <c>bytex.importable</c> strategy provider when loaded with <c>--plugins</c>.
/// </summary>
public sealed class VpinKellyPlugin : IPlugin
{
    public string Id => "renxlice.vpin-kelly-guard";

    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
    }
}
