using Bytex.Core.Plugins;

namespace Bytex.Community.FeeGuard;

/// <summary>
/// Registers the FeeGuard community strategy assembly as a BYTEX plugin.
/// </summary>
public sealed class FeeGuardPlugin : IPlugin
{
    public string Id => "bytex.community.feeguard";

    public string Version => typeof(FeeGuardPlugin).Assembly.GetName().Version?.ToString() ?? "1.0.0";

    public void Register(IPluginRegistry registry)
    {
    }
}
