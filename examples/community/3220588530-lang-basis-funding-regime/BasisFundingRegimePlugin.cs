using Bytex.Core.Plugins;

namespace Bytex.Community.BasisFundingRegime;

/// <summary>
/// Exposes <see cref="BasisFundingRegimeStrategy"/> for discovery by the Bytex CLI and trading node plugin loader.
/// </summary>
public sealed class BasisFundingRegimePlugin : IPlugin
{
    public string Id => "bytex.community.basis-funding-regime";

    public string Version => typeof(BasisFundingRegimePlugin).Assembly.GetName().Version?.ToString() ?? "1.0.0";

    public void Register(IPluginRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
    }
}
