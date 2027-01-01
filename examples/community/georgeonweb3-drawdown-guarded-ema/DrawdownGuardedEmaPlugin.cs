using Bytex.Core.Plugins;

namespace Bytex.Community.DrawdownGuardedEma;

/// <summary>
/// Makes the strategy discoverable when this assembly is loaded as a plugin.
/// The strategy is referenced by type name through the built-in importable provider.
/// </summary>
public sealed class DrawdownGuardedEmaPlugin : IPlugin
{
    public string Id => "bytex.community.drawdown-guarded-ema";

    public string Version => typeof(DrawdownGuardedEmaPlugin).Assembly.GetName().Version?.ToString() ?? "0";

    public void Register(IPluginRegistry registry)
    {
    }
}
