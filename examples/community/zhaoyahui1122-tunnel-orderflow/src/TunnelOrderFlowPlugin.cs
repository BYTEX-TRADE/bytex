using Bytex.Core.Plugins;

namespace TunnelOrderFlow;

/// <summary>Makes the strategy discoverable when this assembly is loaded as a plugin.</summary>
public sealed class TunnelOrderFlowPlugin : IPlugin
{
    public string Id => "zhaoyahui1122.tunnel-orderflow";

    public string Version => typeof(TunnelOrderFlowPlugin).Assembly.GetName().Version?.ToString() ?? "0";

    public void Register(IPluginRegistry registry)
    {
    }
}
