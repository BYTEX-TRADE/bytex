using Bytex.Core.Plugins;

namespace Newgodev.Strategies.PerpAsymBreakoutCarry;

/// <summary>
/// Registers the PerpAsymBreakoutCarry assembly as a loadable BYTEX strategy plugin.
/// </summary>
public sealed class PerpAsymBreakoutCarryPlugin : IPlugin
{
    public string Id => "newgodev.perp-asym-breakout-carry";

    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry)
    {
    }
}
