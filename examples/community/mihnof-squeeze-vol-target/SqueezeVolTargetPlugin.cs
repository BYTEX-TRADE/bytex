using Bytex.Core.Plugins;

namespace Mihnof.SqueezeVolTarget;

/// <summary>
/// Exposes <see cref="SqueezeVolTargetStrategy"/> to the Bytex plugin loader.
/// </summary>
public sealed class SqueezeVolTargetPlugin : IPlugin
{
    public string Id => "mihnof.squeeze-vol-target";

    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry)
    {
    }
}
