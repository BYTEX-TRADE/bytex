using Bytex.Core.Plugins;

namespace XyzyraiMtfAvaxBtcRs;

/// <summary>
/// Plugin manifest exposing <see cref="MtfAvaxBtcRelativeStrength"/>.
/// </summary>
public sealed class MtfAvaxBtcRsPlugin : IPlugin
{
    public string Id => "xyzyrai.mtf_avax_btc_rs";

    public string Version => typeof(MtfAvaxBtcRsPlugin).Assembly.GetName().Version?.ToString() ?? "1.0.0";

    public void Register(IPluginRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
    }
}
