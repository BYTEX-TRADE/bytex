using Bytex.Core.Plugins;

namespace ExitPilot;

/// <summary>Makes this assembly visible to Bytex. Nothing is registered yet.</summary>
public sealed class ExitPilotPlugin : IPlugin
{
    public string Id => "exitpilot";

    public string Version => "0.1.0";

    public void Register(IPluginRegistry registry)
    {
    }
}
