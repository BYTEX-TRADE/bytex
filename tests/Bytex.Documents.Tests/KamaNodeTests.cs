using System.Text.Json;
using Bytex.Core.Indicators;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Documents.Catalog;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Bytex.Documents.Validation;
using Bytex.Indicators;

namespace Bytex.Documents.Tests;

// Why: ind.kama is the document face of KaufmanAdaptiveMovingAverage. The descriptor has to describe
// exactly the indicator the factory builds, the validator has to hold its parameters to the same
// bounds the constructor does, the warm-up plan has to request enough history, and the values the
// node publishes have to be the indicator's own - a node that wraps it differently would look right
// on a chart and disagree with every backtest.
public sealed class KamaNodeTests
{
    private const string KamaDocument = """
        {
          "schemaVersion": "2.0",
          "id": "kama-node",
          "name": "KAMA node",
          "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
          "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
          "nodes": [
            { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
            { "id": "kama", "type": "ind.kama", "params": { "period": 10, "fast": 2, "slow": 30 } },
            { "id": "above", "type": "cond.compare", "params": { "op": "gt", "value": 0 } },
            { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.01" }, "onlyWhenFlat": true } }
          ],
          "edges": [
            { "from": "bars:bars", "to": "kama:bars" },
            { "from": "kama:value", "to": "above:a" },
            { "from": "above:out", "to": "buy:trigger" }
          ],
          "repeat": { "enabled": true }
        }
        """;

    private static StrategyDocument Document => DocumentJson.Deserialize(KamaDocument);

    private static StrategyDocument WithKamaParams(string json) => Document with
    {
        Nodes = [.. Document.Nodes.Select(n => n.Id == "kama" ? n with { Params = JsonDocument.Parse(json).RootElement.Clone() } : n)],
    };

    /// <summary>The description is what a palette, an inspector and a validator all read, so it has to be complete.</summary>
    [Fact]
    public void The_kama_node_describes_its_parameters_and_output()
    {
        NodeTypeDescriptor kama = NodeCatalog.Default.Find("ind.kama")!;

        Assert.Equal(NodeKind.Indicator, kama.Kind);
        Assert.Equal("KAMA", kama.DisplayName);
        Assert.Equal("KAMA {period}/{fast}/{slow}", kama.FaceTemplate);
        Assert.Equal(["period", "fast", "slow", "priceType"], kama.Params.Select(p => p.Name));
        Assert.Equal(["10", "2", "30", "last"], kama.Params.Select(p => p.Default));
        Assert.Equal(["1", "1", "1"], kama.Params.Take(3).Select(p => p.Min));

        PortSpec value = kama.Output("value")!;
        Assert.Equal(ValueKind.Series, value.Kind);
        Assert.Equal(PortUnit.Price, value.Unit);
        Assert.NotNull(kama.Output("ready"));
    }

    [Fact]
    public void A_document_with_a_kama_node_validates_and_runs()
    {
        StrategyDocument document = Document;

        ValidationReport report = new DocumentValidator().Validate(document);
        Assert.True(report.IsValid, string.Join("\n", report.Blocks));

        (_, DocumentStrategy strategy) = Fixtures.RunBacktest(document, bars: 200);
        Assert.True(strategy.LastValues.ContainsKey("kama:value"), "the KAMA node published no value");
        Assert.True(Assert.IsType<bool>(strategy.LastValues["kama:ready"]));
    }

    /// <summary>
    /// KAMA publishes on its period + 1th input; the warm-up plan adds the evaluation bar on top, as it
    /// does for every indicator. Too little history would leave the node uninitialized on the first
    /// live bar.
    /// </summary>
    [Fact]
    public void The_kama_node_warms_up_on_the_period_plus_one_inputs_and_the_evaluation_bar()
    {
        (_, DocumentStrategy strategy) = Fixtures.RunBacktest(Document, bars: 200);

        WarmupState warmup = Assert.Single(strategy.Warmup);
        Assert.Equal(KaufmanAdaptiveMovingAverage.DefaultPeriod + 2, warmup.Needed);
        Assert.True(warmup.Done);
    }

    [Theory]
    [InlineData("""{ "period": 0 }""")]
    [InlineData("""{ "fast": 0 }""")]
    [InlineData("""{ "slow": 0 }""")]
    public void A_kama_parameter_outside_its_bounds_blocks_the_document(string parameters)
    {
        ValidationReport report = new DocumentValidator().Validate(WithKamaParams(parameters));

        Assert.Contains(report.Blocks, b => b.NodeId == "kama" && b.Code == Codes.ParamOutOfRange);
    }

    [Fact]
    public void A_price_type_the_series_does_not_provide_blocks_the_document()
    {
        ValidationReport report = new DocumentValidator().Validate(WithKamaParams("""{ "priceType": "ask" }"""));

        Assert.Contains(report.Blocks, b => b.NodeId == "kama" && b.Code == Codes.ParamInvalid);
    }

    /// <summary>
    /// The node is a wrapper, not a second implementation: on a scripted series every value it publishes
    /// must equal the one KaufmanAdaptiveMovingAverage computes from the same bars, and it must stay
    /// silent for exactly as long as the indicator does.
    /// </summary>
    [Fact]
    public void The_kama_node_publishes_what_the_kama_indicator_computes()
    {
        decimal[] closes =
        [
            100m, 102m, 101m, 104m, 103m, 106m, 110m, 108m, 111m, 109m,
            105m, 107m, 104m, 102m, 106m, 108m, 107m, 109m, 113m, 112m,
            110m, 108m, 111m, 115m, 114m, 112m, 116m, 118m, 117m, 115m,
            119m, 121m, 120m, 118m, 116m, 118m, 122m, 124m, 123m, 121m,
        ];

        using NodeHarness harness = new();
        INodeEvaluator node = harness.Create("ind.kama", new { period = 10, fast = 2, slow = 30 });
        IIndicatorHost host = Assert.IsAssignableFrom<IIndicatorHost>(node);
        (CandleSeries _, IIndicator driven) = Assert.Single(host.Indicators);

        KaufmanAdaptiveMovingAverage indicator = Assert.IsType<KaufmanAdaptiveMovingAverage>(driven);
        Assert.Equal((10, 2, 30), (indicator.Period, indicator.FastPeriod, indicator.SlowPeriod));

        KaufmanAdaptiveMovingAverage expected = new(10, 2, 30);
        int published = 0;
        for (int i = 0; i < closes.Length; i++)
        {
            Bar bar = harness.Candle(i, closes[i]);
            driven.Update(bar);
            expected.Update(bar);

            IReadOnlyDictionary<string, object?> values = harness.Eval(node, i, bar: bar);
            Assert.Equal(expected.IsInitialized, Assert.IsType<bool>(values["ready"]));
            if (!expected.IsInitialized)
            {
                Assert.False(values.ContainsKey("value"), $"bar {i} published a value while KAMA was not initialized");
                continue;
            }

            Assert.Equal(expected.Value, Assert.IsType<decimal>(values["value"]));
            published++;
        }

        // The seed appears at index period - 1 but is not published; the first KAMA is at index period.
        Assert.Equal(closes.Length - 10, published);
    }

    /// <summary>The price type parameter is the indicator's, not a label the node keeps to itself.</summary>
    [Fact]
    public void The_price_type_parameter_reaches_the_indicator()
    {
        using NodeHarness harness = new();
        INodeEvaluator node = harness.Create("ind.kama", new { priceType = "ask" });

        IIndicatorHost host = Assert.IsAssignableFrom<IIndicatorHost>(node);
        KaufmanAdaptiveMovingAverage indicator = Assert.IsType<KaufmanAdaptiveMovingAverage>(Assert.Single(host.Indicators).Indicator);
        Assert.Equal(PriceType.Ask, indicator.PriceType);
    }
}
