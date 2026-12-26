using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Bytex.Documents.Validation;
using Xunit;

namespace Bytex.Documents.Tests;

// Why: a market order larger than a bar's share of volume fills over several bars. A time stop that ran out in the middle
// closed what was there, counted itself as done, and the rest of the entry filled behind it and stayed open for good.
public sealed class TimeStopPartialEntryTests
{
    private const string Document = """
        {
          "schemaVersion": "2.0",
          "id": "time-stop-rest",
          "name": "Time stop during the entry",
          "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
          "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
          "nodes": [
            { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
            { "id": "high", "type": "cond.compare", "params": { "op": "gt", "value": "100" } },
            { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "5" } } },
            { "id": "protect", "type": "risk.exit", "params": {
                "stop": { "anchor": "percent", "offset": { "unit": "percent", "value": "50" } },
                "target": { "unit": "none" },
                "trail": { "enabled": false },
                "timeStopBars": 2
              } }
          ],
          "edges": [
            { "from": "bars:close", "to": "high:a" },
            { "from": "high:out", "to": "buy:trigger" },
            { "from": "buy:position", "to": "protect:position" }
          ],
          "repeat": { "enabled": true }
        }
        """;

    // Each candle trades 10 and gives an order at most a tenth of that, so an entry for 5 needs five of them. The time stop
    // runs out after two. Nothing may be left when the entry is done and the candles go on for another twenty.
    [Fact]
    public void Nothing_is_left_open_when_the_time_stop_runs_out_during_the_entry()
    {
        StrategyDocument document = DocumentJson.Deserialize(Document);
        Assert.True(new DocumentValidator().Validate(document).IsValid);

        Instrument instrument = Fixtures.BtcUsdt();
        CandleSeries series = Fixtures.MinuteBars(instrument);
        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "time-stop" });
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(10_000m, Currencies.USDT)],
        });
        engine.AddData(Enumerable.Range(1, 30).Select(IData (minute) =>
        {
            UnixNanos time = UnixNanos.FromSeconds(60L * minute);
            Price price = instrument.MakePrice(minute == 1 ? 100m : 101m);
            return new Bar(series, price, price, price, price, instrument.MakeQuantity(10m), time, time);
        }));
        engine.AddStrategy(new DocumentStrategy(new DocumentStrategyConfig { Document = document, StrategyId = new StrategyId("Doc-001") }));
        engine.Run();

        ILookup<OrderSide, decimal> traded = engine.GetResult().Fills.ToLookup(f => f.Side, f => f.LastQty.Value);
        Assert.Equal((5m, 5m), (traded[OrderSide.Buy].Sum(), traded[OrderSide.Sell].Sum()));
    }
}
