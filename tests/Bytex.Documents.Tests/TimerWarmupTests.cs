using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Xunit;

namespace Bytex.Documents.Tests;

// "Fire on the first bar" is the first bar an order can be placed on. The timer counted the replayed history too, so a
// document with a slower indicator beside it spent the immediate tick on a warm-up bar and never bought at the start.
public sealed class TimerWarmupTests
{
    private const string Schedule = """
        {
          "schemaVersion": "2.0",
          "id": "timer-warmup",
          "name": "Buy at the start",
          "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
          "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
          "nodes": [
            { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
            { "id": "trend", "type": "ind.sma", "params": { "period": 20 } },
            { "id": "clock", "type": "flow.timer", "params": { "everyBars": 1000, "fireImmediately": true } },
            { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.05" }, "onlyWhenFlat": false } }
          ],
          "edges": [
            { "from": "bars:bars", "to": "trend:bars" },
            { "from": "clock:tick", "to": "buy:trigger" }
          ]
        }
        """;

    [Theory]
    [InlineData(0)]
    [InlineData(60)]
    public void The_immediate_tick_fires_on_the_first_bar_after_warmup(int warmupBars)
    {
        Instrument instrument = Fixtures.BtcUsdt();
        CandleSeries candleSeries = Fixtures.MinuteBars(instrument);
        IReadOnlyList<Bar> all = Fixtures.RandomWalkBars(instrument, candleSeries, warmupBars + 5);

        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "timer-warmup" });
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(1_000_000m, Currencies.USDT)],
        });
        engine.AddData(all.Skip(warmupBars).Cast<IData>());
        engine.AddStrategy(new DocumentStrategy(new DocumentStrategyConfig
        {
            Document = DocumentJson.Deserialize(Schedule),
            StrategyId = new StrategyId("Doc-001"),
            WarmupHistory = [.. all.Take(warmupBars)],
        }));
        engine.Run();

        var order = Assert.Single(engine.Cache.Orders());
        Assert.Equal(all[warmupBars].EventTime, order.CreatedTime);
    }
}
