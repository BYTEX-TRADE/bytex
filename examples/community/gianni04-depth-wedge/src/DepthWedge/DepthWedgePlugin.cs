using Bytex.Core.Plugins;

namespace DepthWedge;

/// <summary>
/// Makes the assembly loadable as a plugin. The strategy is referenced by type name through the built-in importable
/// provider, so there is nothing to register.
/// </summary>
public sealed class DepthWedgePlugin : IPlugin
{
    public string Id => "community.gianni04-depth-wedge";

    public string Version => typeof(DepthWedgePlugin).Assembly.GetName().Version?.ToString() ?? "0";

    public void Register(IPluginRegistry registry)
    {
    }
}
