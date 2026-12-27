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

// Why: risk.exit places its stop when the bar that filled the entry has closed. If that bar went on through the stop, the
// venue refuses it, as real venues do. The node said "protecting ..., stop ..." and held the position with no stop.
public sealed class ExitStopRefusedTests
{
    private const string Document = """
        {
          "schemaVersion": "2.0",
          "id": "filled-by-the-fall",
          "name": "Filled by the fall",
          "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
          "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
          "nodes": [
            { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
            { "id": "low", "type": "cond.compare", "params": { "op": "lt", "value": "100" } },
            { "id": "support", "type": "level.pinned", "params": { "price": "99" } },
            { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "limit", "offset": { "unit": "price", "value": "0" }, "sizing": { "mode": "fixed", "value": "1" } } },
            { "id": "protect", "type": "risk.exit", "params": {
                "stop": { "anchor": "percent", "offset": { "unit": "percent", "value": "1" } },
                "target": { "unit": "none" },
                "trail": { "enabled": false }
              } }
          ],
          "edges": [
            { "from": "bars:close", "to": "low:a" },
            { "from": "low:out", "to": "buy:trigger" },
            { "from": "support:price", "to": "buy:price" },
            { "from": "buy:position", "to": "protect:position" }
          ],
          "repeat": { "enabled": true }
        }
        """;

    // A limit buy rests at 99, so the stop belongs at 98.01. The third candle falls from 99.5 to 97 and fills the entry on
    // the way: at its close the price is already past the stop. The position has to be closed there, at 97. Without that it
    // is still open when the price has fallen to 70.
    [Fact]
    public void A_position_filled_by_a_fall_through_its_stop_is_closed()
    {
        StrategyDocument document = DocumentJson.Deserialize(Document);
        Assert.True(new DocumentValidator().Validate(document).IsValid);

        Instrument instrument = Fixtures.BtcUsdt();
        CandleSeries series = Fixtures.MinuteBars(instrument);
        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "fall" });
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(1_000m, Currencies.USDT)],
        });

        Bar Candle(int minute, decimal open, decimal close)
        {
            UnixNanos time = UnixNanos.FromSeconds(60L * minute);
            return new Bar(series, instrument.MakePrice(open), instrument.MakePrice(Math.Max(open, close)), instrument.MakePrice(Math.Min(open, close)),
                instrument.MakePrice(close), instrument.MakeQuantity(1_000m), time, time);
        }

        engine.AddData([Candle(1, 101m, 101m), Candle(2, 101m, 99.5m), Candle(3, 99.5m, 97m), Candle(4, 97m, 90m), Candle(5, 90m, 80m), Candle(6, 80m, 70m)]);
        engine.AddStrategy(new DocumentStrategy(new DocumentStrategyConfig { Document = document, StrategyId = new StrategyId("Doc-001") }));
        engine.Run();

        Assert.Equal([(OrderSide.Buy, 1m, 99m), (OrderSide.Sell, 1m, 97m)],
            engine.GetResult().Fills.Select(f => (f.Side, f.LastQty.Value, f.LastPx.Value)));
    }
}
