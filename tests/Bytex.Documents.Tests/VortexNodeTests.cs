using System.Text.Json;
using Bytex.Core.Indicators;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Catalog;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Bytex.Documents.Validation;
using Bytex.Indicators;
using Xunit;

namespace Bytex.Documents.Tests;

public sealed class VortexNodeTests
{
    private static Bar ExactBar(NodeHarness h, int minute, decimal high, decimal low, decimal close) =>
        new(Fixtures.MinuteBars(h.Market), h.Market.MakePrice(close), h.Market.MakePrice(high), h.Market.MakePrice(low),
            h.Market.MakePrice(close), h.Market.MakeQuantity(1m), UnixNanos.FromSeconds(60L * minute), UnixNanos.FromSeconds(60L * minute));

    private static StrategyDocument Document(int period)
    {
        return new StrategyDocument
        {
            Id = "vortex-node-check",
            Name = "Vortex node check",
            Instruments = [new InstrumentRef { Ref = "primary", MarketKey = Fixtures.BtcUsdt().Id.Value }],
            CandleSeriesDefinitions = [new CandleSeriesRef { Ref = "main", Instrument = "primary", Step = 1, Aggregation = "minute" }],
            Nodes =
            [
                new NodeDef { Id = "bars", Type = "data.bars", Params = JsonDocument.Parse("""{ "candleSeries": "main" }""").RootElement.Clone() },
                new NodeDef { Id = "v", Type = "ind.vortex", Params = JsonSerializer.SerializeToElement(new { period }) },
                new NodeDef { Id = "gate", Type = "cond.compare", Params = JsonDocument.Parse("""{ "op": "gt", "value": "1" }""").RootElement.Clone() },
                new NodeDef { Id = "entry", Type = "act.order", Params = JsonDocument.Parse("""{ "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.01" }, "onlyWhenFlat": true }""").RootElement.Clone() },
            ],
            Edges =
            [
                new EdgeDef { From = "bars:bars", To = "v:bars" },
                new EdgeDef { From = "v:plus", To = "gate:a" },
                new EdgeDef { From = "gate:out", To = "entry:trigger" },
            ],
        };
    }

    [Fact]
    public void The_descriptor_exposes_the_documented_ports_and_parameters()
    {
        NodeTypeDescriptor descriptor = NodeCatalog.Default.Find("ind.vortex")!;
        Assert.Equal(NodeKind.Indicator, descriptor.Kind);
        Assert.Contains(descriptor.Inputs, p => p.Name == "bars" && p.Kind == ValueKind.Bars);
        Assert.Contains(descriptor.Outputs, p => p.Name == "plus" && p.Kind == ValueKind.Series);
        Assert.Contains(descriptor.Outputs, p => p.Name == "minus" && p.Kind == ValueKind.Series);
        Assert.Contains(descriptor.Outputs, p => p.Name == "value" && p.Kind == ValueKind.Series);
        Assert.Contains(descriptor.Outputs, p => p.Name == "ready" && p.Kind == ValueKind.Bool);
        ParamSpec period = Assert.Single(descriptor.Params, p => p.Name == "period");
        Assert.Equal("14", period.Default);
        Assert.Equal("1", period.Min);
    }

    [Fact]
    public void Node_outputs_match_the_engine_indicator_and_publish_only_after_warmup()
    {
        using NodeHarness h = new();
        INodeEvaluator node = h.Create("ind.vortex", new { period = 2 });
        IIndicator indicator = ((IIndicatorHost)node).Indicators.Single().Indicator;
        Assert.IsType<VortexIndicator>(indicator);

        (decimal H, decimal L, decimal C)[] bars = [(10m, 8m, 9m), (12m, 9m, 11m), (13m, 10m, 12m), (14m, 10m, 13m), (12m, 9m, 11m)];
        for (int i = 0; i < bars.Length; i++)
        {
            Bar bar = ExactBar(h, i, bars[i].H, bars[i].L, bars[i].C);
            indicator.Update(bar);
            IReadOnlyDictionary<string, object?> values = h.Eval(node, i, bar: bar);
            Assert.Equal(i >= 2, Assert.IsType<bool>(values["ready"]));
            if (i < 2)
            {
                Assert.False(values.ContainsKey("plus"));
                Assert.False(values.ContainsKey("minus"));
                Assert.False(values.ContainsKey("value"));
            }
            else
            {
                Assert.Equal(((VortexIndicator)indicator).PlusVi, Assert.IsType<decimal>(values["plus"]));
                Assert.Equal(((VortexIndicator)indicator).MinusVi, Assert.IsType<decimal>(values["minus"]));
                Assert.Equal(((VortexIndicator)indicator).Value, Assert.IsType<decimal>(values["value"]));
            }
        }
    }

    [Fact]
    public void The_official_vector_publishes_exact_ratios_on_the_third_bar()
    {
        using NodeHarness h = new();
        INodeEvaluator node = h.Create("ind.vortex", new { period = 2 });
        IIndicator indicator = ((IIndicatorHost)node).Indicators.Single().Indicator;

        Bar b0 = ExactBar(h, 0, 10m, 8m, 9m);
        indicator.Update(b0);
        h.Eval(node, 0, bar: b0);

        Bar b1 = ExactBar(h, 1, 12m, 9m, 11m);
        indicator.Update(b1);
        h.Eval(node, 1, bar: b1);

        Bar b2 = ExactBar(h, 2, 13m, 10m, 12m);
        indicator.Update(b2);
        IReadOnlyDictionary<string, object?> values = h.Eval(node, 2, bar: b2);
        Assert.Equal(true, values["ready"]);
        Assert.Equal(8m / 6m, values["plus"]);
        Assert.Equal(3m / 6m, values["minus"]);
        Assert.Equal(5m / 6m, values["value"]);
    }

    [Fact]
    public void A_full_flat_window_publishes_zero_ratios_once_ready()
    {
        using NodeHarness h = new();
        INodeEvaluator node = h.Create("ind.vortex", new { period = 3 });
        IIndicator indicator = ((IIndicatorHost)node).Indicators.Single().Indicator;

        for (int i = 0; i < 5; i++)
        {
            Bar bar = ExactBar(h, i, 50m, 50m, 50m);
            indicator.Update(bar);
            IReadOnlyDictionary<string, object?> values = h.Eval(node, i, bar: bar);
            Assert.Equal(i >= 3, values["ready"]);
            if (i >= 3)
            {
                Assert.Equal(0m, values["plus"]);
                Assert.Equal(0m, values["minus"]);
                Assert.Equal(0m, values["value"]);
            }
        }
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(14, true)]
    [InlineData(0, false)]
    [InlineData(-3, false)]
    public void The_document_validator_enforces_period_bounds(int period, bool valid)
    {
        ValidationReport report = new DocumentValidator().Validate(Document(period));
        Assert.Equal(valid, report.IsValid);
        if (!valid)
        {
            Assert.Contains(report.Blocks, b => b.NodeId == "v");
        }
        else
        {
            Assert.DoesNotContain(report.Blocks, b => b.NodeId == "v");
        }
    }

    [Fact]
    public void A_document_using_vortex_runs_in_a_real_backtest_and_publishes_values()
    {
        (Bytex.Backtest.BacktestResult result, Bytex.Documents.Runtime.DocumentStrategy strategy) = Fixtures.RunBacktest(Document(14), bars: 400);
        Assert.NotNull(result);
        Assert.True(strategy.LastValues.ContainsKey("v:ready"));
        Assert.True(strategy.LastValues.ContainsKey("v:plus"));
        Assert.True(strategy.LastValues.ContainsKey("v:minus"));
        Assert.True(strategy.LastValues.ContainsKey("v:value"));
        Assert.Equal(true, strategy.LastValues["v:ready"]);
        Assert.True(Convert.ToDecimal(strategy.LastValues["v:plus"]) >= 0m);
        Assert.True(Convert.ToDecimal(strategy.LastValues["v:minus"]) >= 0m);
        Assert.Equal(Convert.ToDecimal(strategy.LastValues["v:plus"]) - Convert.ToDecimal(strategy.LastValues["v:minus"]), Convert.ToDecimal(strategy.LastValues["v:value"]));
        Assert.True(strategy.Warmup.Count > 0 && strategy.Warmup[0].Needed == 15);
    }
}