using Bytex.Core.Plugins;

namespace Bytex.Community.IFP;

/// <summary>Marks the IFP assembly as a loadable Bytex plugin; strategies use the built-in importable provider.</summary>
public sealed class IfpPlugin : IPlugin
{
    public string Id => "bytex.community.ifp";

    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
    }
}
