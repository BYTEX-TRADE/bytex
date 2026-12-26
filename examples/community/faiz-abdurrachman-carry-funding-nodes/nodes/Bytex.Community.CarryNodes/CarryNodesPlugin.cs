using Bytex.Core.Plugins;
using Bytex.Documents.Catalog;

namespace Bytex.Community.CarryNodes;

/// <summary>
/// Registers two restart-safe custom document nodes under the <c>carry.*</c> prefix:
/// <c>carry.fundingZScore</c> (deduplicated 8h funding-rate z-score and carry-to-fee filter) and
/// <c>carry.equityDrawdownGuard</c> (true MTM high-water-mark circuit breaker with post-loss cooldown).
/// </summary>
public sealed class CarryNodesPlugin : IPlugin, INodeTypeProvider
{
    public const string Prefix = "carry";

    public string Id => "bytex.community.carry";

    public string Version => typeof(CarryNodesPlugin).Assembly.GetName().Version?.ToString() ?? "1.0.0";

    public string TypePrefix => Prefix;

    public void Register(IPluginRegistry registry)
    {
    }

    public IEnumerable<NodeTypeDescriptor> NodeTypes()
    {
        yield return FundingZScoreNode.Describe();
        yield return EquityDrawdownGuardNode.Describe();
    }
}
