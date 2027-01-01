using Bytex.Core.Plugins;

namespace ZoeLeaf.EfficiencyRegime;

/// <summary>
/// Exposes <see cref="EfficiencyRegimeStrategy"/> when this assembly is loaded via <c>bytex --plugins</c>.
/// </summary>
public sealed class EfficiencyRegimePlugin : IPlugin
{
    public string Id => "zoe-leaf.efficiency-regime";

    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry)
    {
    }
}
