using Bytex.Core.Plugins;

namespace BreadthVolParity.Strategy;

/// <summary>
/// Exposes <see cref="BreadthVolParityRotation"/> to BYTEX's built-in <c>bytex.importable</c> strategy provider.
/// </summary>
public sealed class BreadthVolParityPlugin : IPlugin
{
    public string Id => "community.saiyidinafadhailamal.breadth-vol-parity";

    public string Version => typeof(BreadthVolParityPlugin).Assembly.GetName().Version?.ToString() ?? "1.0.0";

    public void Register(IPluginRegistry registry)
    {
    }
}
