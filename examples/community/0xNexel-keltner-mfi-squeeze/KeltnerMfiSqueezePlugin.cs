using Bytex.Core.Plugins;

namespace Bytex.Community.KeltnerMfiSqueeze;

/// <summary>
/// Exposes the Keltner-MFI volatility squeeze strategy when loaded via <c>--plugins</c>.
/// </summary>
public sealed class KeltnerMfiSqueezePlugin : IPlugin
{
    public string Id => "community.0xnexel.keltner-mfi-squeeze";

    public string Version => typeof(KeltnerMfiSqueezePlugin).Assembly.GetName().Version?.ToString() ?? "1.0.0";

    public void Register(IPluginRegistry registry)
    {
    }
}
