using Bytex.Core.Plugins;

namespace Kangmochi.PathGuardedBracket;

/// <summary>
/// Exposes <see cref="PathGuardedBracketStrategy"/> to <c>bytex --plugins</c> via the built-in importable provider.
/// </summary>
public sealed class PathGuardedBracketPlugin : IPlugin
{
    public string Id => "kangmochi.path-guarded-bracket";

    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry)
    {
    }
}
