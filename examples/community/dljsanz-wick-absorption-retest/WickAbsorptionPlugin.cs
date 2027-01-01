using Bytex.Core.Plugins;

namespace Dljsanz.WickAbsorption;

/// <summary>
/// Registers the assembly as a discoverable Bytex strategy plugin.
/// </summary>
public sealed class WickAbsorptionPlugin : IPlugin
{
    public string Id => "dljsanz.wick-absorption-retest";

    public string Version => typeof(WickAbsorptionPlugin).Assembly.GetName().Version?.ToString() ?? "0.1.0";

    public void Register(IPluginRegistry registry)
    {
    }
}
