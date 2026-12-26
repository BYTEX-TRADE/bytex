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

// Why: when a position grows, risk.exit amends its stop to the new size. If the market has already gone through the
// stop, the amended order fills at once and the position is gone before the call returns. The node then went on to
// cover "the rest" with an order for zero, which cannot be built, and the exception stopped the whole strategy.
//
// All it takes is an entry that filled in two parts with a gap through the stop between them.
public sealed class ExitClosedByAmendmentTests
{
    private const string Document = """
        {
          "schemaVersion": "2.0",
          "id": "gap-through-the-stop",
          "name": "Gap through the stop",
          "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
          "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
          "nodes": [
            { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
            { "id": "clock", "type": "flow.timer", "params": { "everyBars": 4, "fireImmediately": true } },
            { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "limit", "offset": { "unit": "price", "value": "0" }, "sizing": { "mode": "fixed", "value": "1" } } },
            { "id": "protect", "type": "risk.exit", "params": {
                "stop": { "anchor": "percent", "offset": { "unit": "percent", "value": "1" } },
                "target": { "unit": "none" },
                "trail": { "enabled": false }
              } }
          ],
          "edges": [
            { "from": "clock:tick", "to": "buy:trigger" },
            { "from": "bars:close", "to": "buy:price" },
            { "from": "buy:position", "to": "protect:position" }
          ],
          "repeat": { "enabled": true }
        }
        """;

    [Fact]
    public void A_stop_that_fills_while_it_is_resized_leaves_the_strategy_running()
    {
        StrategyDocument document = DocumentJson.Deserialize(Document);
        Assert.True(new DocumentValidator().Validate(document).IsValid);

        Instrument instrument = Fixtures.BtcUsdt();
        CandleSeries series = Fixtures.MinuteBars(instrument);
        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "gap" });
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(1_000m, Currencies.USDT)],
            BarVolumeShare = 1m,
        });

        // The entry wants 1 at 100 and the first bar has only 0.6 to give. The market stays above it for a bar, and
        // the stop goes to 99. The third bar opens at 97: the other 0.4 fills, and the stop has been passed.
        Bar Candle(int minute, decimal price, decimal volume)
        {
            UnixNanos time = UnixNanos.FromSeconds(60L * minute);
            Price p = instrument.MakePrice(price);
            return new Bar(series, p, p, p, p, instrument.MakeQuantity(volume), time, time);
        }

        engine.AddData([Candle(1, 100m, 0.6m), Candle(2, 100.5m, 50m), Candle(3, 97m, 50m), Candle(4, 97m, 50m), Candle(5, 97m, 50m), Candle(6, 97m, 50m)]);
        DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = document, StrategyId = new StrategyId("Doc-001") });
        engine.AddStrategy(strategy);
        engine.Run();
        BacktestResult result = engine.GetResult();

        Assert.Empty(result.FaultedStrategies);
        Assert.Equal([(OrderSide.Buy, 0.6m), (OrderSide.Buy, 0.4m), (OrderSide.Sell, 1m), (OrderSide.Buy, 1m)],
            result.Fills.Select(f => (f.Side, f.LastQty.Value)));
    }
}
