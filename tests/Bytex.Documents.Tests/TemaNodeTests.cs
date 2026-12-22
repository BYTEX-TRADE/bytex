using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Catalog;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Bytex.Documents.Validation;
using Bytex.Indicators;

namespace Bytex.Documents.Tests;

// Why: wiring TripleExponentialMovingAverage into the document catalog means a JSON strategy document
// can evaluate `ind.tema` directly without C#. Verify the catalog descriptor, validation, and runtime
// output parity against TripleExponentialMovingAverage itself.
public sealed class TemaNodeTests
{
    private const string TemaDocument = """
        {
          "schemaVersion": "2.0",
          "id": "tema-node-parity",
          "name": "TEMA node parity",
          "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
          "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
          "parameters": [ { "name": "period", "type": "int", "value": "7", "min": "1", "max": "200" } ],
          "nodes": [
            { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
            { "id": "tema", "type": "ind.tema", "params": { "period": { "$param": "period" } } },
            { "id": "above", "type": "cond.compare", "params": { "op": "gt" } },
            { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.01" }, "onlyWhenFlat": true } }
          ],
          "edges": [
            { "from": "bars:bars", "to": "tema:bars" },
            { "from": "bars:close", "to": "above:a" },
            { "from": "tema:value", "to": "above:b" },
            { "from": "above:out", "to": "buy:trigger" }
          ],
          "repeat": { "enabled": true }
        }
        """;

    [Fact]
    public void Catalog_exposes_ind_tema_with_price_unit_and_standard_ports()
    {
        NodeTypeDescriptor? descriptor = NodeCatalog.Default.Find("ind.tema");
        Assert.NotNull(descriptor);
        Assert.Equal(NodeKind.Indicator, descriptor!.Kind);
        Assert.Equal("TEMA", descriptor.DisplayName);
        Assert.Equal("TEMA {period}", descriptor.FaceTemplate);
        Assert.Equal(PortUnit.Price, descriptor.Output("value")!.Unit);
        Assert.Equal(ValueKind.Bool, descriptor.Output("ready")!.Kind);
        Assert.Equal("20", descriptor.Param("period")!.Default);
        Assert.NotNull(descriptor.Param("priceType"));
    }

    [Fact]
    public void Document_strategy_with_ind_tema_matches_indicator_output_and_readiness()
    {
        StrategyDocument doc = DocumentJson.Deserialize(TemaDocument);
        ValidationReport report = new DocumentValidator().Validate(doc);
        Assert.True(report.IsValid, string.Join("; ", report.Findings.Select(f => f.ToString())));

        Instrument instrument = Fixtures.BtcUsdt();
        CandleSeries series = Fixtures.MinuteBars(instrument);
        IReadOnlyList<Bar> bars = Fixtures.RandomWalkBars(instrument, series, 60);

        // Run through 6 bars: TEMA(7) should still be warming up (ready == false, value unpublished).
        (_, DocumentStrategy warming) = RunDoc(doc, instrument, bars.Take(6));
        Assert.Equal(false, warming.LastValues["tema:ready"]);
        Assert.False(warming.LastValues.ContainsKey("tema:value"));

        // Run through all 60 bars: ind.tema:value must match TripleExponentialMovingAverage(7) exactly.
        (_, DocumentStrategy full) = RunDoc(doc, instrument, bars);
        TripleExponentialMovingAverage expected = new(7);
        foreach (Bar bar in bars)
        {
            expected.Update(bar);
        }

        Assert.Equal(true, full.LastValues["tema:ready"]);
        Assert.Equal(expected.Value, (decimal)full.LastValues["tema:value"]!);
    }

    private static (BacktestResult Result, DocumentStrategy Strategy) RunDoc(StrategyDocument doc, Instrument instrument, IEnumerable<Bar> bars)
    {
        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "tema-doc" });
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(1_000_000m, Currencies.USDT), new Money(10m, Currencies.BTC)],
        });
        engine.AddData(bars.Cast<IData>());
        DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = doc, StrategyId = new StrategyId("TemaDoc-001") });
        engine.AddStrategy(strategy);
        engine.Run();
        return (engine.GetResult(), strategy);
    }
}
