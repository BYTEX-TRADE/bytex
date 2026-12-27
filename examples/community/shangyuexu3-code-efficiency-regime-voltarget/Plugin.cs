using Bytex.Core.Plugins;

namespace Shangyuexu3.EfficiencyRegime;

/// <summary>
/// Plugin entry point making <see cref="EfficiencyRegimeStrategy"/> discoverable
/// via <c>--plugins</c> and the built-in <c>bytex.importable</c> strategy provider.
/// </summary>
public sealed class EfficiencyRegimePlugin : IPlugin
{
    public string Id => "shangyuexu3.efficiency-regime";

    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry)
    {
    }
}
