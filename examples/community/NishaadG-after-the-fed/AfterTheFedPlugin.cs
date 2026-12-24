using Bytex.Core.Plugins;

namespace Bytex.Community.AfterTheFed;

/// <summary>Lets <c>--plugins</c> load this assembly. The strategy itself is found by its type name.</summary>
public sealed class AfterTheFedPlugin : IPlugin
{
    public string Id => "bytex.community.after-the-fed";

    public string Version => typeof(AfterTheFedPlugin).Assembly.GetName().Version?.ToString() ?? "0";

    public void Register(IPluginRegistry registry)
    {
    }
}
