using Babyhex7.LiquidityGatedBookPressure;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Data;

namespace Babyhex7.LiquidityGatedBookPressure.Tests;

// The engine publishes a book snapshot on a timer every interval, from its cache, also while the data has a gap
// (the backtests here jump a month between days). The strategy must take its time from the book's own last update,
// or it never sees the gap: no new session, no fresh warm-up, and a halted risk governor stays halted for good.
//
// Day 1: ten quiet minutes. Day 2 starts two hours later: quiet, then from minute `breakoutMinute` the mid jumps to
// 100.50 with a bid-heavy book. Warm-up is 5 minutes, so a breakout at minute 4 of day 2 must not be traded.
public sealed class SessionGapTests
{
    private const string InstrumentJsonText =
        """{"kind":"CurrencyPair","id":"bx-market:v2/BINANCE/BTCUSDT","rawSymbol":"BTCUSDT","assetClass":"crypto","instrumentClass":"spot","quoteCurrency":"USDT","baseCurrency":"BTC","settlementCurrency":"USDT","isInverse":false,"pricePrecision":2,"sizePrecision":5,"priceIncrement":"0.01","sizeIncrement":"0.00001","multiplier":"1","lotSize":"0.00001","minQuantity":"0.00001","marginInit":0,"marginMaint":0,"marginSource":"unrecorded","makerFee":0.001,"takerFee":0.001,"eventTime":0,"createdTime":0}""";

    private static readonly DateTimeOffset Day1 = new(2024, 1, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Day2 = Day1.AddHours(2);

    [Fact]
    public void A_gap_in_the_data_starts_a_new_session_with_its_own_warm_up()
    {
        BacktestResult result = Run(breakoutMinute: 4);
        Assert.DoesNotContain(result.Fills, f => f.Side == OrderSide.Buy);

        // Control: the same breakout after day 2's warm-up is traded, so the refusal above is the warm-up's.
        BacktestResult afterWarmup = Run(breakoutMinute: 7);
        Assert.Contains(afterWarmup.Fills, f => f.Side == OrderSide.Buy);
    }

    private static BacktestResult Run(int breakoutMinute)
    {
        Instrument instrument = InstrumentJson.Deserialize(InstrumentJsonText);
        using BacktestEngine engine = new(new BacktestEngineConfig());
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = instrument.Venue,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(100_000m, Currencies.USDT)],
            BookType = BookType.L2,
        });

        List<IData> books = [];
        ulong sequence = 0;
        for (int second = 0; second < 10 * 60; second++)
        {
            books.Add(Book(instrument.Id, Day1.AddSeconds(second), breakout: false, ++sequence));
        }

        for (int second = 0; second < (breakoutMinute + 2) * 60; second++)
        {
            books.Add(Book(instrument.Id, Day2.AddSeconds(second), breakout: second >= breakoutMinute * 60, ++sequence));
        }

        engine.AddData(books);
        engine.AddStrategy(new LiquidityGatedBookPressure(new LiquidityGatedBookPressureConfig
        {
            StrategyId = new StrategyId("LGBP-TEST"),
            MarketKey = instrument.Id,
            WarmupMinutes = 5,
            BreakoutMinutes = 3,
            TrendMinutes = 0,
            VolMinutes = 3,
            PressureSmoothing = 1,
            DepthQualityRatio = 0m,
            DepthWindowMinutes = 4,
            NoEntryAfterUtc = TimeSpan.FromHours(23),
        }));
        engine.Run();
        return engine.GetResult();
    }

    private static OrderBookDepth Book(MarketKey market, DateTimeOffset time, bool breakout, ulong sequence)
    {
        decimal bestAsk = breakout ? 100.51m : 100.01m;
        decimal bestBid = breakout ? 100.49m : 99.99m;
        decimal bids = breakout ? 300m : 100m;
        List<BookLevel> askLevels = [];
        List<BookLevel> bidLevels = [];
        for (int k = 0; k < 10; k++)
        {
            askLevels.Add(new BookLevel(new Price(bestAsk + 0.01m * k, 2), new Quantity(100m, 5)));
            bidLevels.Add(new BookLevel(new Price(bestBid - 0.01m * k, 2), new Quantity(bids, 5)));
        }

        UnixNanos ts = UnixNanos.FromDateTimeOffset(time);
        return new OrderBookDepth(market, bidLevels, askLevels, RecordFlags.Snapshot, sequence, ts, ts);
    }
}
