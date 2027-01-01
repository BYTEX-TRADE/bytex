using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Bytex.Documents.Validation;

namespace Bytex.Documents.Tests;

// Why: a document that waits for its entry has to learn that there will be none. act.order says so on `rejected`;
// the concepts page promises the same of act.bracket, which had no such port to wire.
public sealed class BracketRejectedTests
{
    private const string Document = """
        {
          "schemaVersion": "2.0",
          "id": "bracket-rejected",
          "name": "Count refused brackets",
          "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
          "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
          "nodes": [
            { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
            { "id": "signal", "type": "cond.compare", "params": { "op": "gt", "value": 0 } },
            { "id": "buy", "type": "act.bracket", "params": { "side": "buy", "sizing": { "mode": "fixed", "value": "1" } } },
            { "id": "refusals", "type": "flow.counter", "params": { "target": 100 } }
          ],
          "edges": [
            { "from": "bars:close", "to": "signal:a" },
            { "from": "signal:out", "to": "buy:trigger" },
            { "from": "bars:volume", "to": "buy:quantity" },
            { "from": "bars:low", "to": "buy:stop" },
            { "from": "bars:high", "to": "buy:target" },
            { "from": "buy:rejected", "to": "refusals:increment" }
          ],
          "repeat": { "enabled": true }
        }
        """;

    [Fact]
    public void A_refused_bracket_entry_pulses_rejected()
    {
        StrategyDocument document = DocumentJson.Deserialize(Document);
        ValidationReport report = new DocumentValidator().Validate(document);
        Assert.True(report.IsValid, string.Join("; ", report.Findings.Select(f => f.Code + " " + f.Message)));

        Instrument instrument = Fixtures.BtcUsdt();
        CandleSeries series = Fixtures.MinuteBars(instrument);
        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "bracket-rejected" });
        engine.AddInstrument(instrument);
        // One USDT cannot pay for the wired quantity (a whole bar's volume), so the entry is refused.
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(1m, Currencies.USDT)],
        });
        engine.AddData(Fixtures.RandomWalkBars(instrument, series, 3).Cast<IData>());
        DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = document, StrategyId = new StrategyId("Doc-001") });
        engine.AddStrategy(strategy);
        engine.Run();

        Assert.Contains(engine.TradingRuntime.Cache.Orders(), o => o.Status is OrderStatus.Denied or OrderStatus.Rejected);
        // The trigger stays up, so one bracket is sent and refused once; the pulse must not repeat on later bars.
        Assert.Equal(1, Convert.ToInt32(strategy.LastValues["refusals:count"], System.Globalization.CultureInfo.InvariantCulture));
        Assert.Single(strategy.Decisions, d => d.Kind == "rejected" && d.NodeId == "buy");
    }
}
