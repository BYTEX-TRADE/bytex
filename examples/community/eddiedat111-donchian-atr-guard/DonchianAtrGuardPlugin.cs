using Bytex.Core.Plugins;

namespace Eddiedat111.DonchianAtrGuard;

/// <summary>
/// Makes the strategy discoverable when this assembly is loaded as a plugin.
/// The strategy itself is referenced by type name through the built-in
/// importable provider.
/// </summary>
public sealed class DonchianAtrGuardPlugin : IPlugin
{
    public string Id => "eddiedat111.donchian-atr-guard";

    public string Version => typeof(DonchianAtrGuardPlugin).Assembly.GetName().Version?.ToString() ?? "0";

    public void Register(IPluginRegistry registry)
    {
    }
}
