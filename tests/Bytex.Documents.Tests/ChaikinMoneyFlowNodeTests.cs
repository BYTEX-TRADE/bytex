using Bytex.Core.Model.Data;
using Bytex.Core.Model.Instruments;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Bytex.Documents.Validation;
using Bytex.Indicators;

namespace Bytex.Documents.Tests;

// Why: `ind.cmf` in a document is a second way to reach the ChaikinMoneyFlow class, through the catalog, the
// validator, the runtime's bar registration and the node's own publication rules. The class alone cannot show
// that wiring is right - that the node is fed bars, that it publishes nothing until its window is full, and that
// what it publishes is the class's value rather than a number of its own. So the document is run on the same
// deterministic bars the class is fed directly, and the two are held to each other.
public sealed class ChaikinMoneyFlowNodeTests
{
    private const int Period = 3;

    private const string CmfDocument = """
        {
          "schemaVersion": "2.0",
          "id": "cmf-node",
          "name": "Chaikin money flow node",
          "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
          "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
          "nodes": [
            { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
            { "id": "cmf", "type": "ind.cmf", "params": { "period": 3 } },
            { "id": "avg", "type": "ind.ema", "params": { "period": 5 } },
            { "id": "gate", "type": "cond.compare", "params": { "op": "gt", "value": "0" } },
            { "id": "entry", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.01" }, "onlyWhenFlat": true } }
          ],
          "edges": [
            { "from": "bars:bars", "to": "cmf:bars" },
            { "from": "bars:bars", "to": "avg:bars" },
            { "from": "avg:value", "to": "gate:a" },
            { "from": "gate:out", "to": "entry:trigger" }
          ]
        }
        """;

    private static DocumentStrategy Run(int bars)
    {
        StrategyDocument document = DocumentJson.Deserialize(CmfDocument);
        ValidationReport report = new DocumentValidator().Validate(document);
        Assert.True(report.IsValid, string.Join("; ", report.Findings.Select(f => f.Code + " " + f.Message)));

        (_, DocumentStrategy strategy) = Fixtures.RunBacktest(document, bars: bars);
        return strategy;
    }

    /// <summary>The class fed the same bars <see cref="Fixtures.RunBacktest"/> generates: same instrument, same seed.</summary>
    private static ChaikinMoneyFlow ExpectedOnTheRunBacktestBars(int bars)
    {
        Instrument instrument = Fixtures.BtcUsdt();
        ChaikinMoneyFlow cmf = new(Period);
        foreach (Bar bar in Fixtures.RandomWalkBars(instrument, Fixtures.MinuteBars(instrument), bars))
        {
            cmf.Update(bar);
        }

        return cmf;
    }

    [Fact]
    public void Nothing_is_published_until_the_window_is_full()
    {
        // One bar short of the period: the class has nowhere near a reading yet, and the node must not invent
        // one - a value published here would be traded on as a full window's closing pressure.
        DocumentStrategy strategy = Run(bars: Period - 1);

        Assert.False(Assert.IsType<bool>(strategy.LastValues["cmf:ready"]));
        Assert.False(strategy.LastValues.ContainsKey("cmf:value"));
        Assert.False(ExpectedOnTheRunBacktestBars(Period - 1).IsInitialized);
    }

    [Fact]
    public void The_node_value_matches_the_ChaikinMoneyFlow_class_on_the_same_bars()
    {
        const int bars = 50;
        DocumentStrategy strategy = Run(bars);
        ChaikinMoneyFlow expected = ExpectedOnTheRunBacktestBars(bars);

        // The premise, held explicitly so this cannot pass by examining nothing.
        Assert.True(expected.IsInitialized);
        Assert.InRange(expected.Value, -1m, 1m);

        Assert.True(Assert.IsType<bool>(strategy.LastValues["cmf:ready"]));
        Assert.Equal(expected.Value, Assert.IsType<decimal>(strategy.LastValues["cmf:value"]));
    }
}
