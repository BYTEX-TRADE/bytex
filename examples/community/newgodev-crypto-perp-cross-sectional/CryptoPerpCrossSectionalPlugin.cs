using Bytex.Core.Plugins;

namespace Newgodev.Strategies.CryptoPerpCrossSectional;

/// <summary>
/// Registers the CryptoPerpCrossSectional assembly as a loadable BYTEX strategy plugin.
/// </summary>
public sealed class CryptoPerpCrossSectionalPlugin : IPlugin
{
    public string Id => "newgodev.crypto-perp-cross-sectional";

    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry)
    {
    }
}
