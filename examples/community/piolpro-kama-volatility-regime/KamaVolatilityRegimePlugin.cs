using Bytex.Core.Plugins;

namespace Bytex.Community.KamaVolatilityRegime;

/// <summary>
/// Makes <see cref="KamaVolatilityRegime"/> discoverable when this assembly is loaded with --plugins.
/// The strategy is referenced by type name through the built-in importable provider.
/// </summary>
public sealed class KamaVolatilityRegimePlugin : IPlugin
{
    public string Id => "bytex.community.kama-volatility-regime";

    public string Version => typeof(KamaVolatilityRegimePlugin).Assembly.GetName().Version?.ToString() ?? "0";

    public void Register(IPluginRegistry registry)
    {
    }
}
