using Bytex.Core.Model.Positions;
using Bytex.Documents.Runtime;
using Xunit;

namespace Bytex.Documents.Tests;

// Why: a percent move is measured against the size of the entry, not its sign. Position.RealizedReturn
// already divides by the absolute entry. data.position divided by the signed entry, so a long opened
// below zero that then rose reported a loss.
public sealed class PositionUnrealizedPctNegativeEntryTests
{
    [Theory]
    [InlineData(1, -20, -10, 50)]
    [InlineData(1, -20, -30, -50)]
    [InlineData(-1, -20, -10, -50)]
    [InlineData(-1, -20, -30, 50)]
    [InlineData(1, 100, 110, 10)]
    public void Unrealized_percent_keeps_the_sign_of_the_profit(int size, int entry, int mark, int expected)
    {
        using NodeHarness h = new();
        INodeEvaluator node = h.Create("data.position");
        Position position = h.Open(size, entry, node);
        Assert.Equal(entry, position.AvgPxOpen);
        IReadOnlyDictionary<string, object?> values = h.Eval(node, 1, bar: h.Candle(1, mark));
        Assert.Equal((decimal)expected, (decimal)values["unrealizedPct"]!);
    }
}
