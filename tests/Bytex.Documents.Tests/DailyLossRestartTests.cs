using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.TradingRuntime;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;

namespace Bytex.Documents.Tests;

// Why: risk.dailyLoss is the guard that stops a strategy trading once the UTC day's loss limit is hit.
// A restart in the middle of that day must not hand the strategy a fresh allowance.
public sealed class DailyLossRestartTests
{
    private const string Document = """
        {
          "schemaVersion": "2.0",
          "id": "daily-loss-restart",
          "name": "Daily loss guard across a restart",
          "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
          "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "hour", "priceType": "last", "source": "provider" } ],
          "nodes": [
            { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
            { "id": "daily", "type": "risk.dailyLoss", "params": { "limit": "100", "unit": "quote" } },
            { "id": "above", "type": "cond.compare", "params": { "op": "gte", "value": "850" } },
            { "id": "entryCond", "type": "cond.all" },
            { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "1" }, "onlyWhenFlat": true } },
            { "id": "exit", "type": "risk.exit", "params": {
                "stop": { "anchor": "entry", "offset": { "unit": "price", "value": "200" } },
                "target": { "unit": "none" },
                "trail": { "enabled": false }
              } }
          ],
          "edges": [
            { "from": "bars:close", "to": "above:a" },
            { "from": "above:out", "to": "entryCond:a" },
            { "from": "daily:ok", "to": "entryCond:b" },
            { "from": "entryCond:out", "to": "buy:trigger" },
            { "from": "buy:position", "to": "exit:position" }
          ],
          "repeat": { "enabled": true }
        }
        """;

    private static UnixNanos Utc(int day, int hour) =>
        UnixNanos.FromDateTimeOffset(new DateTimeOffset(2025, 1, day, hour, 0, 0, TimeSpan.Zero));

    private static Bar MakeBar(Instrument instrument, CandleSeries series, UnixNanos ts, decimal open, decimal high, decimal low, decimal close) =>
        new(series, instrument.MakePrice(open), instrument.MakePrice(high), instrument.MakePrice(low), instrument.MakePrice(close), instrument.MakeQuantity(10m), ts, ts);

    private static (BacktestResult Result, DocumentStrategy Strategy) Run(IEnumerable<IData> data, IDictionary<string, byte[]>? savedState = null)
    {
        Instrument instrument = Fixtures.BtcUsdt();
        using BacktestEngine engine = new(new BacktestEngineConfig
        {
            RunId = savedState is null ? "daily-loss" : "daily-loss-restart",
            TradingRuntime = new TradingRuntimeConfig { Environment = TradingEnvironment.Backtest, LoadState = savedState is not null, SaveState = false },
        });
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(100_000m, Currencies.USDT), new Money(10m, Currencies.BTC)],
            FeeModel = new FixedFeeModel(Money.Zero(Currencies.USDT)),
        });
        engine.AddData(data);
        DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = DocumentJson.Deserialize(Document), StrategyId = new StrategyId("Doc-001") });
        engine.AddStrategy(strategy);
        if (savedState is not null)
        {
            engine.TradingRuntime.Cache.SaveRuntimeModuleState(strategy.RuntimeModuleId, savedState);
        }

        engine.Run();
        return (engine.GetResult(), strategy);
    }

    [Fact(Skip = "BUG: #749 - risk.dailyLoss forgets the day's loss after a restart")]
    public void A_loss_taken_before_a_restart_still_counts_after_it_on_the_same_day()
    {
        Instrument instrument = Fixtures.BtcUsdt();
        CandleSeries series = new(instrument.Id, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last));

        IData[] beforeRestart =
        [
            // 10:00: close 1000 >= 850 -> long 1 BTC @ 1000, stop @ 800.
            MakeBar(instrument, series, Utc(1, 10), 1000m, 1000m, 1000m, 1000m),
            // 11:00: low 750 hits the stop @ 800 -> -200 USDT today, past the 100 limit.
            MakeBar(instrument, series, Utc(1, 11), 900m, 900m, 750m, 840m),
        ];
        (_, DocumentStrategy first) = Run(beforeRestart);
        Assert.Equal(-200m, (decimal)first.LastValues["daily:todayPnl"]!);
        Assert.False((bool)first.LastValues["daily:ok"]!);

        IData[] afterRestart =
        [
            // 12:00, same UTC day: close 860 >= 850 would enter, but today's loss limit is already used up.
            MakeBar(instrument, series, Utc(1, 12), 850m, 860m, 850m, 860m),
        ];
        (BacktestResult result, DocumentStrategy restarted) = Run(afterRestart, first.Save());

        Assert.Equal(-200m, (decimal)restarted.LastValues["daily:todayPnl"]!);
        Assert.False((bool)restarted.LastValues["daily:ok"]!);
        Assert.Empty(result.Positions);
    }
}
