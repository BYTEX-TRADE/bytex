using Bytex.Core.Plugins;

namespace ZoeLeaf.MtfIchimokuBracket;

/// <summary>
/// Exposes <see cref="MtfIchimokuBracketStrategy"/> when this assembly is loaded via <c>bytex --plugins</c>.
/// </summary>
public sealed class MtfIchimokuBracketPlugin : IPlugin
{
    public string Id => "zoe-leaf.mtf-ichimoku-bracket";

    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry)
    {
    }
}
