using Bytex.Documents.Catalog;

namespace Bytex.Documents.Tests;

// The Chaikin money flow as a strategy document sees it: an ind.cmf node fed bars, with the
// indicator's own default period, so a document and a hand-written strategy agree on what
// "CMF" without a period means.
public sealed class ChaikinMoneyFlowNodeTests
{
    [Fact]
    public void The_catalog_offers_cmf_as_a_bar_fed_indicator_node()
    {
        NodeTypeDescriptor? node = NodeCatalog.Default.Find("ind.cmf");

        Assert.True(node is not null, "ind.cmf is missing from the catalog");
        Assert.Equal(NodeKind.Indicator, node!.Kind);
        Assert.Contains(node.Inputs, input => input.Name == "bars" && input.Required);
        Assert.Contains(node.Outputs, output => output.Name == "value");
        Assert.Contains(node.Outputs, output => output.Name == "ready");
    }

    [Fact]
    public void The_node_defaults_to_the_indicators_own_period()
    {
        NodeTypeDescriptor node = NodeCatalog.Default.Find("ind.cmf")!;
        ParamSpec period = node.Params.Single(p => p.Name == "period");

        Assert.Equal("20", period.Default);
    }
}
