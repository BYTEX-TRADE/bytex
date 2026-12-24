using Bytex.Core.Plugins;

namespace Bytex.Community.VolTargetChandelier;

/// <summary>
/// Registers the volatility-targeted Chandelier momentum strategy assembly as a BYTEX plugin.
/// </summary>
public sealed class VolTargetChandelierPlugin : IPlugin
{
    /// <inheritdoc />
    public string Id => "community.gamerhro987-spec.vol-target-chandelier";

    /// <inheritdoc />
    public string Version => typeof(VolTargetChandelierPlugin).Assembly.GetName().Version?.ToString() ?? "1.0.0";

    /// <inheritdoc />
    public void Register(IPluginRegistry registry)
    {
    }
}
