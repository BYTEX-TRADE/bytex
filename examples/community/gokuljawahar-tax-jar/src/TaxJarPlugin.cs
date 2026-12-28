using Bytex.Core.Plugins;

namespace TaxJar;

/// <summary>Lets the bytex command line find this assembly. The strategy itself is loaded by type name.</summary>
public sealed class TaxJarPlugin : IPlugin
{
    public string Id => "community.gokuljawahar.tax-jar";

    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry)
    {
    }
}
