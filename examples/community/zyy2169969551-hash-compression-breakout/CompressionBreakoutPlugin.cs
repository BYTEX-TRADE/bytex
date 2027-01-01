using Bytex.Core.Plugins;

namespace Bytex.Community.CompressionBreakout;

/// <summary>Makes the strategy discoverable when loaded as a plugin.</summary>
public sealed class CompressionBreakoutPlugin : IPlugin
{
    public string Id => "bytex.community.compression-breakout";
    public string Version => "1.0.0";
    public void Register(IPluginRegistry registry)
    {
    }
}
