using Bytex.Core.Plugins;

namespace Bytex.Community.VolTargetTrend;

/// <summary>
/// Makes <see cref="VolTargetTrend"/> discoverable when this assembly is loaded with --plugins.
/// Strategies are referenced by type name through the built-in importable provider.
/// </summary>
public sealed class VolTargetTrendPlugin : IPlugin
{
    public string Id => "bytex.community.vol-target-trend";

    public string Version => typeof(VolTargetTrendPlugin).Assembly.GetName().Version?.ToString() ?? "0";

    public void Register(IPluginRegistry registry)
    {
    }
}
