using Bytex.Core.Plugins;

namespace Bytex.Community.KeltnerCompressionBreakout;

/// <summary>Makes this assembly discoverable by the CLI plugin loader.</summary>
public sealed class KeltnerCompressionBreakoutPlugin : IPlugin
{
    public string Id => "community.keltner-compression-breakout";

    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry)
    {
    }
}
