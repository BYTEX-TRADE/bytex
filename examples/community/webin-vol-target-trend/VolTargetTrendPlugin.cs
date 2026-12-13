using Bytex.Core.Plugins;

namespace Webin.Community;

/// <summary>
/// Registers the compiled volatility-targeted trend strategy assembly as a BYTEX plugin.
/// </summary>
public sealed class VolTargetTrendPlugin : IPlugin
{
    public string Id => "webin.vol-target-trend";

    public string Version => typeof(VolTargetTrendPlugin).Assembly.GetName().Version?.ToString() ?? "0.1.0";

    public void Register(IPluginRegistry registry)
    {
    }
}
