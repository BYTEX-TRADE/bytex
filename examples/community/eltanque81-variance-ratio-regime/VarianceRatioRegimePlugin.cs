using Bytex.Core.Plugins;

namespace Bytex.Community.VarianceRatioRegime;

/// <summary>
/// Makes <see cref="VarianceRatioRegime"/> discoverable when this assembly is loaded with --plugins.
/// The strategy is referenced by type name through the built-in importable provider.
/// </summary>
public sealed class VarianceRatioRegimePlugin : IPlugin
{
    public string Id => "bytex.community.variance-ratio-regime";

    public string Version => typeof(VarianceRatioRegimePlugin).Assembly.GetName().Version?.ToString() ?? "0";

    public void Register(IPluginRegistry registry)
    {
    }
}
