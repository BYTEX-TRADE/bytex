using Bytex.Backtest;
using Bytex.Core.Caching;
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

public sealed class PartialFillCountTests
{
    private static readonly UnixNanos Start = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero));
    private const long Minute = 60_000_000_000L;

    private static Bar MakeBar(Instrument instrument, CandleSeries series, int minute, decimal open, decimal high, decimal low, decimal close, decimal volume)
    {
        UnixNanos ts = Start.AddNanos(minute * Minute);
        return new Bar(series, instrument.MakePrice(open), instrument.MakePrice(high), instrument.MakePrice(low), instrument.MakePrice(close),
            instrument.MakeQuantity(volume), ts, ts);
    }

    private static (BacktestResult Result, DocumentStrategy Strategy, ICache Cache) Run(StrategyDocument document, IEnumerable<Bar> bars)
    {
        ValidationReport report = new DocumentValidator().Validate(document);
        Assert.True(report.IsValid, string.Join("; ", report.Findings.Select(f => f.Code + " " + f.Message)));

        CurrencyPair instrument = Fixtures.BtcUsdt();
        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "partial-fill-count" });
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(100_000m, Currencies.USDT)],
            FeeModel = new FixedFeeModel(Money.Zero(Currencies.USDT)),
            FillSizing = FillSizing.AvailableSize,
            BarVolumeShare = 0.1m,
        });
        engine.AddData(bars.Cast<IData>());
        DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = document, StrategyId = new StrategyId("Doc-001") });
        engine.AddStrategy(strategy);
        engine.Run();
        return (engine.GetResult(), strategy, engine.TradingRuntime.Cache);
    }

    [Fact]
    public void Act_ladder_counts_each_filled_level_once_across_partial_fills()
    {
        // Two buy limit levels of 1.0 BTC each at 100 and 90. Each bar has volume 5.0 with 10% share (0.5 BTC max per bar),
        // so each level fills in two partial fills of 0.5 BTC across two bars.
        StrategyDocument document = DocumentJson.Deserialize("""
            {
              "schemaVersion": "2.0",
              "id": "ladder-partial-fills",
              "name": "Ladder partial fill count",
              "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
              "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
              "nodes": [
                { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
                { "id": "gate", "type": "cond.compare", "params": { "op": "gt", "value": "0" } },
                { "id": "fromPx", "type": "level.pinned", "params": { "price": "100" } },
                { "id": "toPx", "type": "level.pinned", "params": { "price": "90" } },
                { "id": "lad", "type": "act.ladder", "params": { "side": "buy", "levels": 2, "sizing": { "mode": "fixed", "value": "2" }, "postOnly": false } }
              ],
              "edges": [
                { "from": "bars:close", "to": "gate:a" },
                { "from": "gate:out", "to": "lad:trigger" },
                { "from": "fromPx:price", "to": "lad:from" },
                { "from": "toPx:price", "to": "lad:to" }
              ]
            }
            """);

        CurrencyPair instrument = Fixtures.BtcUsdt();
        CandleSeries series = Fixtures.MinuteBars(instrument);

        // After bar 1: level 1 (100) is only half filled (0.5 / 1.0); filledCount must still be 0.
        Bar[] afterOnePartial =
        [
            MakeBar(instrument, series, 0, 105m, 105m, 105m, 105m, 5m),
            MakeBar(instrument, series, 1, 105m, 105m, 99m, 101m, 5m),
        ];
        (_, DocumentStrategy midRun, ICache midCache) = Run(document, afterOnePartial);
        Assert.Equal(1, midCache.Orders().Count(o => o.Status == OrderStatus.PartiallyFilled));
        Assert.Equal(0m, (decimal)midRun.LastValues["lad:filledCount"]!);
        Assert.Equal(true, midRun.LastValues["lad:working"]);

        // After bar 4: both levels have completed in two pieces each (4 fills total across 2 orders); filledCount must be 2.
        Bar[] fullRun =
        [
            .. afterOnePartial,
            MakeBar(instrument, series, 2, 101m, 101m, 99m, 101m, 5m),
            MakeBar(instrument, series, 3, 101m, 101m, 89m, 91m, 5m),
            MakeBar(instrument, series, 4, 91m, 91m, 89m, 91m, 5m),
        ];
        (BacktestResult result, DocumentStrategy strategy, ICache cache) = Run(document, fullRun);
        Assert.Equal(4, result.Fills.Count);
        Assert.Equal(2, cache.Orders().Count(o => o.Status == OrderStatus.Filled));
        Assert.Equal(2m, (decimal)strategy.LastValues["lad:filledCount"]!);
        Assert.Equal(false, strategy.LastValues["lad:working"]);
    }
}
