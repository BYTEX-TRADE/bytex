using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Bytex.Data;

namespace Bytex.Backtest.Tests;

// Why: SubscribeOrderBook(..., interval) promises periodic snapshots (docs/concepts/strategies.md). A book fed by
// OrderBookDepth records must reach OnOrderBook at that cadence, and the same book state must not arrive twice.
public sealed class BookSnapshotIntervalTests
{
    private static readonly MarketKey _key = MarketKey.Parse("bx-market:v2/BINANCE/BTCUSDT");
    private const string _instrumentText =
        """{"kind":"CurrencyPair","id":"bx-market:v2/BINANCE/BTCUSDT","rawSymbol":"BTCUSDT","assetClass":"crypto","instrumentClass":"spot","quoteCurrency":"USDT","baseCurrency":"BTC","settlementCurrency":"USDT","isInverse":false,"pricePrecision":2,"sizePrecision":5,"priceIncrement":"0.01","sizeIncrement":"0.00001","multiplier":"1","lotSize":"0.00001","minQuantity":"0.00001","marginInit":0,"marginMaint":0,"marginSource":"unrecorded","makerFee":0.001,"takerFee":0.001,"eventTime":0,"createdTime":0}""";

    private static readonly DateTimeOffset _t0 = new(2024, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan _interval = TimeSpan.FromSeconds(1);

    [Fact(Skip = "BUG: #3346")]
    public void Depth_fed_snapshots_arrive_no_more_often_than_the_subscription_interval()
    {
        // 20 depth records, 100 ms apart, over 1.9 s. With a 1 s interval, consecutive OnOrderBook calls are >= 1 s apart.
        var seen = Run(Enumerable.Range(0, 20).Select(i => _t0.AddMilliseconds(100 * i)));

        var gaps = seen.Zip(seen.Skip(1), (a, b) => b.Clock.ToDateTimeOffset() - a.Clock.ToDateTimeOffset()).ToList();
        Assert.NotEmpty(gaps);
        int tooClose = gaps.Count(gap => gap < _interval);
        Assert.True(tooClose == 0, $"{seen.Count} OnOrderBook calls in 1.9 s; {tooClose} of {gaps.Count} gaps are shorter than the 1 s interval");
    }

    [Fact(Skip = "BUG: #3346")]
    public void Each_depth_fed_book_state_reaches_the_strategy_once()
    {
        // 5 depth records, exactly one interval apart: 5 book states, no gaps in the data.
        var seen = Run(Enumerable.Range(0, 5).Select(i => _t0.AddSeconds(i)));

        var repeated = seen.GroupBy(s => s.TsLast).Where(g => g.Count() > 1)
            .Select(g => $"book {(g.Key.ToDateTimeOffset() - _t0).TotalMilliseconds} ms x{g.Count()}").ToList();
        Assert.True(repeated.Count == 0, $"{seen.Count} OnOrderBook calls for 5 book states; repeated: {string.Join(", ", repeated)}");
    }

    private static List<(UnixNanos Clock, UnixNanos TsLast)> Run(IEnumerable<DateTimeOffset> times)
    {
        Instrument instrument = InstrumentJson.Deserialize(_instrumentText);
        using BacktestEngine engine = new(new BacktestEngineConfig());
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = instrument.Venue,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(100_000m, Currencies.USDT)],
            BookType = BookType.L2,
        });
        ulong sequence = 0;
        engine.AddData(times.Select(t =>
        {
            UnixNanos ts = UnixNanos.FromDateTimeOffset(t);
            return (IData)new OrderBookDepth(_key,
                [new BookLevel(new Price(99.99m, 2), new Quantity(1m, 5))],
                [new BookLevel(new Price(100.01m, 2), new Quantity(1m, 5))],
                RecordFlags.Snapshot, ++sequence, ts, ts);
        }).ToList());
        Recorder recorder = new(new StrategyConfig { StrategyId = new StrategyId("REC-001") });
        engine.AddStrategy(recorder);
        engine.Run();
        return recorder.Seen;
    }

    private sealed class Recorder(StrategyConfig config) : Strategy<StrategyConfig>(config)
    {
        public List<(UnixNanos Clock, UnixNanos TsLast)> Seen { get; } = [];

        protected override void OnStart() => SubscribeOrderBook(_key, BookType.L2, 10, _interval);

        protected override void OnOrderBook(OrderBook book) => Seen.Add((Clock.Timestamp, book.TsLast));
    }
}
