using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Bytex.Documents.Validation;

namespace Bytex.Documents.Tests;

// Why: WarmupPlan.ScalarParams previously resolved {$param} references only against numeric plan.Parameters and
// ignored plan.TextParameters, omitting string and enum document parameter values from ConditionSnapshot.Params.
public sealed class WarmupTextParamSnapshotTests
{
    private const string DocumentWithTextParam = """
        {
          "schemaVersion": "2.0",
          "id": "snapshot-text-param",
          "name": "Snapshot text param",
          "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
          "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
          "parameters": [
            { "name": "cmpOp", "type": "enum", "label": "Op", "value": "gt", "choices": [ "gt", "lt" ] },
            { "name": "threshold", "type": "decimal", "label": "Threshold", "value": "0", "min": "0", "max": "1000000", "step": "1" }
          ],
          "nodes": [
            { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
            { "id": "cmp", "type": "cond.compare", "params": { "op": { "$param": "cmpOp" }, "value": { "$param": "threshold" } } },
            { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": 0.01 } } }
          ],
          "edges": [
            { "from": "bars:close", "to": "cmp:a" },
            { "from": "cmp:out", "to": "buy:trigger" }
          ],
          "repeat": { "enabled": true }
        }
        """;

    [Fact]
    public void Condition_snapshot_resolves_text_and_enum_document_parameters()
    {
        StrategyDocument doc = DocumentJson.Deserialize(DocumentWithTextParam);
        Assert.True(new DocumentValidator().Validate(doc).IsValid);

        Instrument instrument = Fixtures.BtcUsdt();
        CandleSeries series = Fixtures.MinuteBars(instrument);
        IReadOnlyList<Bar> bars = Fixtures.RandomWalkBars(instrument, series, 3);

        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "text-param-snapshot" });
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(1_000_000m, Currencies.USDT), new Money(10m, Currencies.BTC)],
        });
        engine.AddData(bars.Cast<IData>());
        DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = doc, StrategyId = new StrategyId("Doc-Snap") });
        engine.AddStrategy(strategy);
        engine.Run();

        ConditionSnapshot cmp = Assert.Single(strategy.LastFrame!.Conditions, c => c.NodeId == "cmp");
        Assert.Equal("gt", cmp.Params["op"]);
        Assert.Equal("0", cmp.Params["value"]);
    }
}
