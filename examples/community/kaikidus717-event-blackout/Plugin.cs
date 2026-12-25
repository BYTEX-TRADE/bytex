using Bytex.Core.Plugins;

namespace Bytex.Community.EventBlackout;

/// <summary>
/// Makes <see cref="EventBlackoutStrategy"/> discoverable when this assembly is loaded
/// with <c>--plugins</c>. The strategy is referenced by type name through the built-in
/// <c>bytex.importable</c> provider, the same way the shipped examples are.
/// </summary>
public sealed class EventBlackoutPlugin : IPlugin
{
    public string Id => "bytex.community.eventblackout";

    public string Version => typeof(EventBlackoutPlugin).Assembly.GetName().Version?.ToString() ?? "0";

    public void Register(IPluginRegistry registry)
    {
    }
}
