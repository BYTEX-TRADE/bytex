using System.Text.Json;
using Bytex.Core.Model.Data;
using Bytex.Documents.Catalog;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;

namespace Bytex.Documents.Tests;

public class VortexNodeTests
{
    [Theory]
    [InlineData("{}", 14)]
    [InlineData("{\"period\":6}", 6)]
    public void The_node_publishes_both_lines_from_the_bar_after_the_period(string settings, int period)
    {
        Assert.Equal("14", NodeCatalog.Default.Find("ind.vortex")!.Params.Single(p => p.Name == "period").Default);
        StrategyDocument d = Fixtures.Example("ema-cross");
        d = d with
        {
            Nodes = [.. d.Nodes, new NodeDef { Id = "vortex", Type = "ind.vortex", Params = JsonSerializer.Deserialize<JsonElement>(settings) }],
            Edges = [.. d.Edges, new EdgeDef { From = "bars:bars", To = "vortex:bars" }],
        };

        DocumentStrategy early = Fixtures.RunBacktest(d, period).Strategy;
        Assert.Equal(false, early.LastValues["vortex:ready"]);
        Assert.False(early.LastValues.ContainsKey("vortex:plusVi"));
        Assert.False(early.LastValues.ContainsKey("vortex:minusVi"));

        foreach (int count in new[] { period + 1, 40 })
        {
            IReadOnlyList<Bar> bars = Fixtures.RandomWalkBars(Fixtures.BtcUsdt(), Fixtures.MinuteBars(Fixtures.BtcUsdt()), count);
            (decimal plus, decimal minus) = Textbook(bars, period);
            Assert.NotEqual(plus, minus);

            DocumentStrategy run = Fixtures.RunBacktest(d, count).Strategy;
            Assert.Equal(true, run.LastValues["vortex:ready"]);
            Assert.Equal(plus, run.LastValues["vortex:plusVi"]);
            Assert.Equal(minus, run.LastValues["vortex:minusVi"]);
        }
    }

    private static (decimal Plus, decimal Minus) Textbook(IReadOnlyList<Bar> bars, int period)
    {
        decimal plus = 0m, minus = 0m, trueRange = 0m;
        for (int i = bars.Count - period; i < bars.Count; i++)
        {
            decimal high = bars[i].High.Value, low = bars[i].Low.Value, close = bars[i - 1].Close.Value;
            plus += Math.Abs(high - bars[i - 1].Low.Value);
            minus += Math.Abs(low - bars[i - 1].High.Value);
            trueRange += Math.Max(high, close) - Math.Min(low, close);
        }

        return (plus / trueRange, minus / trueRange);
    }
}
