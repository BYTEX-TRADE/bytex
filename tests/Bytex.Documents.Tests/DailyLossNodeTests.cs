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

// Why: risk.dailyLoss guards a strategy against trading further after realising a UTC day's loss limit.
// Positions that close on the opening bar of a new UTC day (for example an overnight stop-loss filling before
// the graph evaluates that bar) belong to the new day and must not be absorbed into the new day's baseline.
public sealed class DailyLossNodeTests
{
    private static string Document(decimal dailyLimit = 100m, decimal stopOffset = 200m) => $$"""
        {
          "schemaVersion": "2.0",
          "id": "daily-loss-rollover",
          "name": "Daily loss guard across UTC day rollover",
          "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
          "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "hour", "priceType": "last", "source": "provider" } ],
          "nodes": [
            { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
            { "id": "daily", "type": "risk.dailyLoss", "params": { "limit": "{{dailyLimit}}", "unit": "quote" } },
            { "id": "above", "type": "cond.compare", "params": { "op": "gte", "value": "850" } },
            { "id": "entryCond", "type": "cond.all" },
            { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "1" }, "onlyWhenFlat": true } },
            { "id": "exit", "type": "risk.exit", "params": {
                "stop": { "anchor": "entry", "offset": { "unit": "price", "value": "{{stopOffset}}" } },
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

    private static UnixNanos Utc(int year, int month, int day, int hour, int minute = 0) =>
        UnixNanos.FromDateTimeOffset(new DateTimeOffset(year, month, day, hour, minute, 0, TimeSpan.Zero));

    private static Bar MakeBar(Instrument instrument, CandleSeries series, UnixNanos ts, decimal open, decimal high, decimal low, decimal close) =>
        new(series, instrument.MakePrice(open), instrument.MakePrice(high), instrument.MakePrice(low), instrument.MakePrice(close), instrument.MakeQuantity(10m), ts, ts);

    private static (BacktestResult Result, DocumentStrategy Strategy) Run(IEnumerable<IData> data, decimal dailyLimit = 100m, decimal stopOffset = 200m)
    {
        StrategyDocument document = DocumentJson.Deserialize(Document(dailyLimit, stopOffset));
        ValidationReport report = new DocumentValidator().Validate(document);
        Assert.True(report.IsValid, string.Join("; ", report.Findings.Select(f => f.Code + " " + f.Message)));

        Instrument instrument = Fixtures.BtcUsdt();
        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "daily-loss" });
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(100_000m, Currencies.USDT), new Money(10m, Currencies.BTC)],
            FeeModel = new FixedFeeModel(Money.Zero(Currencies.USDT)),
        });
        engine.AddData(data);
        DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = document, StrategyId = new StrategyId("Doc-001") });
        engine.AddStrategy(strategy);
        engine.Run();
        return (engine.GetResult(), strategy);
    }

    [Fact]
    public void Opening_bar_stop_loss_on_new_utc_day_counts_toward_todays_loss_and_blocks_reentry()
    {
        Instrument instrument = Fixtures.BtcUsdt();
        CandleSeries series = new(instrument.Id, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last));

        IData[] data =
        [
            // Day 1 22:00: close 1000 >= 850 -> enters long 1 BTC @ 1000, stop placed @ 800.
            MakeBar(instrument, series, Utc(2025, 1, 1, 22), 1000m, 1000m, 1000m, 1000m),
            // Day 1 23:00: close 840 < 850 (above stop 800) -> position stays open, entry edge resets.
            MakeBar(instrument, series, Utc(2025, 1, 1, 23), 900m, 900m, 840m, 840m),
            // Day 2 00:00: low 750 triggers stop @ 800 (-200 USDT loss, limit is 100), close 860 >= 850 tries to re-enter.
            MakeBar(instrument, series, Utc(2025, 1, 2, 0), 840m, 860m, 750m, 860m),
        ];

        (BacktestResult result, DocumentStrategy strategy) = Run(data, dailyLimit: 100m, stopOffset: 200m);

        Assert.Equal(-200m, (decimal)strategy.LastValues["daily:todayPnl"]!);
        Assert.False((bool)strategy.LastValues["daily:ok"]!);
        Assert.Single(result.Positions);
    }

    [Fact]
    public void Prior_day_loss_resets_at_utc_midnight_when_new_day_has_no_fills()
    {
        Instrument instrument = Fixtures.BtcUsdt();
        CandleSeries series = new(instrument.Id, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last));

        IData[] data =
        [
            // Day 1 21:00: enters long 1 BTC @ 1000, stop @ 800.
            MakeBar(instrument, series, Utc(2025, 1, 1, 21), 1000m, 1000m, 1000m, 1000m),
            // Day 1 22:00: stops out @ 800 (-200 USDT on Day 1); close 840 < 850 resets entry edge.
            MakeBar(instrument, series, Utc(2025, 1, 1, 22), 900m, 900m, 750m, 840m),
            // Day 1 23:00: close 860 >= 850, but Day 1 daily loss limit is breached -> blocked.
            MakeBar(instrument, series, Utc(2025, 1, 1, 23), 850m, 860m, 850m, 860m),
            // Day 2 00:00: new UTC day with no fills -> todayPnl resets to 0, ok becomes true, re-entry fires.
            MakeBar(instrument, series, Utc(2025, 1, 2, 0), 860m, 860m, 860m, 860m),
        ];

        (BacktestResult result, DocumentStrategy strategy) = Run(data, dailyLimit: 100m, stopOffset: 200m);

        Assert.Equal(0m, (decimal)strategy.LastValues["daily:todayPnl"]!);
        Assert.True((bool)strategy.LastValues["daily:ok"]!);
        Assert.Equal(2, result.Positions.Count);
    }

    [Fact]
    public void Fill_closing_after_last_bar_of_prior_day_is_not_charged_to_the_next_day()
    {
        Instrument instrument = Fixtures.BtcUsdt();
        CandleSeries series = new(instrument.Id, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last));

        IData[] data =
        [
            // Day 1 22:00: enters long 1 BTC @ 1000, stop @ 800.
            MakeBar(instrument, series, Utc(2025, 1, 1, 22), 1000m, 1000m, 1000m, 1000m),
            // Day 1 23:00: close 840 resets entry edge while position remains open.
            MakeBar(instrument, series, Utc(2025, 1, 1, 23), 900m, 900m, 840m, 840m),
            // Day 1 23:30: quote breaches stop @ 800 and closes position with -200 USDT still on Day 1.
            new QuoteTick(instrument.Id, instrument.MakePrice(790m), instrument.MakePrice(790m), instrument.MakeQuantity(10m), instrument.MakeQuantity(10m), Utc(2025, 1, 1, 23, 30), Utc(2025, 1, 1, 23, 30)),
            // Day 2 00:00: new UTC day with no Day 2 fills -> todayPnl is 0 and ok is true.
            MakeBar(instrument, series, Utc(2025, 1, 2, 0), 860m, 860m, 860m, 860m),
        ];

        (BacktestResult result, DocumentStrategy strategy) = Run(data, dailyLimit: 100m, stopOffset: 200m);

        Assert.Equal(0m, (decimal)strategy.LastValues["daily:todayPnl"]!);
        Assert.True((bool)strategy.LastValues["daily:ok"]!);
        Assert.Equal(2, result.Positions.Count);
    }

    [Fact]
    public void Fill_closing_after_utc_midnight_before_first_bar_of_new_day_trips_daily_loss_limit()
    {
        Instrument instrument = Fixtures.BtcUsdt();
        CandleSeries series = new(instrument.Id, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last));

        IData[] data =
        [
            // Day 1 22:00: enters long 1 BTC @ 1000, stop @ 800.
            MakeBar(instrument, series, Utc(2025, 1, 1, 22), 1000m, 1000m, 1000m, 1000m),
            // Day 1 23:00: close 840 resets entry edge while position remains open.
            MakeBar(instrument, series, Utc(2025, 1, 1, 23), 900m, 900m, 840m, 840m),
            // Day 2 00:15: quote fills stop @ 790 (-210 USDT) on Day 2 before Day 2's first bar closes.
            new QuoteTick(instrument.Id, instrument.MakePrice(790m), instrument.MakePrice(790m), instrument.MakeQuantity(10m), instrument.MakeQuantity(10m), Utc(2025, 1, 2, 0, 15), Utc(2025, 1, 2, 0, 15)),
            // Day 2 01:00: first bar of Day 2 tries to re-enter at close 860 >= 850, must be blocked.
            MakeBar(instrument, series, Utc(2025, 1, 2, 1), 850m, 860m, 850m, 860m),
        ];

        (BacktestResult result, DocumentStrategy strategy) = Run(data, dailyLimit: 100m, stopOffset: 200m);

        Assert.Equal(-210m, (decimal)strategy.LastValues["daily:todayPnl"]!);
        Assert.False((bool)strategy.LastValues["daily:ok"]!);
        Assert.Single(result.Positions);
    }
}
