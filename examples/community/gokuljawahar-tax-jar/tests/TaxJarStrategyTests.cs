using Bytex.Backtest;
using Bytex.Core.Engines;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Xunit;

namespace TaxJar.Tests;

public sealed class TaxJarStrategyTests
{
    private static readonly Venue _venue = new("SIM");

    private static readonly CurrencyPair _coin = Coin("BTCUSDT", Currencies.BTC);

    private static CurrencyPair Coin(string symbol, Currency currency) => new(new InstrumentSpec
    {
        Id = new MarketKey(new Symbol(symbol), _venue),
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Spot,
        QuoteCurrency = Currencies.USDT,
        BaseCurrency = currency,
        PricePrecision = 2,
        SizePrecision = 0,
        PriceIncrement = new Price(0.01m, 2),
        SizeIncrement = new Quantity(1m, 0),
        MakerFee = 0m,
        TakerFee = 0m,
    });

    private static readonly CandleSeries _series = new(_coin.Id, new SamplingRule(4, SamplingMethod.Hour, PriceType.Last));

    /// <summary>Flat candles, so every fill is at the close and the sums can be done by hand.</summary>
    private static List<IData> Candles(DateTimeOffset firstClose, params decimal[] closes) =>
        [.. closes.Select((close, i) =>
        {
            UnixNanos ts = UnixNanos.FromDateTimeOffset(firstClose.AddHours(4 * i));
            Price price = new(close, 2);
            return (IData)new Bar(_series, price, price, price, price, new Quantity(1_000_000m, 0), ts, ts);
        })];

    private static BacktestEngine Engine(TaxJarStrategy strategy, List<IData> candles, decimal cash)
    {
        BacktestEngine engine = new();
        engine.AddInstrument(_coin);
        engine.AddVenue(new SimulatedVenueConfig { Venue = _venue, StartingBalances = [new Money(cash, Currencies.USDT)] });
        engine.AddData(candles);
        engine.AddStrategy(strategy);
        return engine;
    }

    private static TaxJarConfig Config(int period = 3, decimal share = 1m) => new()
    {
        CandleSeries = [_series],
        EmaPeriod = period,
        MaxCoinShare = share,
    };

    private static decimal Cash(BacktestEngine engine) => engine.Cache.AccountForVenue(_venue)!.BalanceTotal(Currencies.USDT)!.Value.Amount;

    [Fact]
    public void One_winning_trade_fills_the_jar_and_the_next_buy_leaves_it_alone()
    {
        TaxJarStrategy strategy = new(Config());

        List<IData> candles = Candles(new(2023, 5, 1, 0, 0, 0, TimeSpan.Zero), 100, 100, 100, 200, 300, 220, 400);
        using BacktestEngine engine = Engine(strategy, candles, 10_000m);
        engine.Run();

        // Averages: 100, 100, 100, 150, 225, 222.50, 311.25. Close 200 is above 150: buy 10000 / 200.02 = 49.99, so 49.
        // Close 220 is below 222.50: sell 49 at 220. Gain 49 x 20 = 980.
        // Tax 980 x 0.312 = 305.76. Money 10980, of which 10674.24 may be spent: 10674.24 / 400.02 = 26.68, so 26 coins.
        Assert.Equal(980m, strategy.Ledger.YearProfit);
        Assert.Equal(305.76m, strategy.Ledger.Jar);
        BacktestResult result = engine.GetResult();
        Assert.Equal([49m, 49m, 26m], result.Fills.Take(3).Select(f => f.LastQty.Value));
    }

    [Fact]
    public void Half_the_account_is_the_most_one_coin_may_take()
    {
        TaxJarStrategy strategy = new(Config(share: 0.5m));
        using BacktestEngine engine = Engine(strategy, Candles(new(2023, 5, 1, 0, 0, 0, TimeSpan.Zero), 100, 100, 100, 200), 10_000m);
        engine.Run();

        // 5000 / 200.02 = 24.99.
        Assert.Equal(24m, engine.GetResult().Fills[0].LastQty.Value);
    }

    [Fact]
    public void Two_coins_get_a_quarter_each_and_share_one_jar()
    {
        CurrencyPair other = Coin("ETHUSDT", Currencies.ETH);
        CandleSeries otherSeries = new(other.Id, _series.Spec);
        DateTimeOffset start = new(2023, 5, 1, 0, 0, 0, TimeSpan.Zero);
        decimal[] closes = [100, 100, 100, 200, 300, 220];
        TaxJarStrategy strategy = new(new TaxJarConfig { CandleSeries = [_series, otherSeries], EmaPeriod = 3 });
        using BacktestEngine engine = Engine(strategy, Candles(start, closes), 10_000m);
        engine.AddInstrument(other);
        engine.AddData(Candles(start, closes).Cast<Bar>().Select(b => (IData)(b with { CandleSeries = otherSeries })));
        engine.Run();

        // First coin: 2500 / 200.02 = 12.50, so 12 for 2400. Second: a quarter of the same 10000, so 12 again.
        // Each sale gains 12 x 20 = 240. One jar: 480 x 0.312 = 149.76.
        Assert.Equal([12m, 12m, 12m, 12m], engine.GetResult().Fills.Select(f => f.LastQty.Value));
        Assert.Equal(149.76m, strategy.Ledger.Jar);
    }

    [Theory]
    [InlineData(true, 2)]
    [InlineData(false, 3)]
    public void Buying_stops_once_the_jar_is_bigger_than_the_profit_and_resumes_on_1_April(bool useJar, int expectedBuys)
    {
        // Win: buy at 200, sell at 220. Lose: buy at 400, sell at 200. After that the year is down but still owes tax.
        // The fourth rise, to 400 again, comes before 1 April; the fifth comes after it.
        TaxJarStrategy strategy = new(Config() with { UseJar = useJar });
        decimal[] closes = [100, 100, 100, 200, 300, 220, 400, 200, 400];
        DateTimeOffset start = new(2023, 3, 28, 0, 0, 0, TimeSpan.Zero);
        using BacktestEngine engine = Engine(strategy, Candles(start, closes), 10_000m);
        engine.Run();

        Assert.True(strategy.Ledger.YearProfit < 0m);
        Assert.Equal(305.76m, strategy.Ledger.Jar);
        Assert.Equal(useJar, strategy.StoppedForTheYear);
        Assert.Equal(expectedBuys, engine.GetResult().Fills.Count(f => f.Side == OrderSide.Buy));
    }

    [Fact]
    public void A_stopped_strategy_buys_again_at_the_first_candle_of_the_new_Indian_tax_year()
    {
        // Same losing year, with the price then held just above the average until after 1 April.
        decimal[] closes = [100, 100, 100, 200, 300, 220, 400, 200, .. Enumerable.Range(0, 24).Select(i => 400m + i)];
        DateTimeOffset start = new(2023, 3, 28, 0, 0, 0, TimeSpan.Zero);
        TaxJarStrategy strategy = new(Config());
        using BacktestEngine engine = Engine(strategy, Candles(start, closes), 10_000m);
        engine.Run();

        FillReportRow third = engine.GetResult().Fills.Where(f => f.Side == OrderSide.Buy).ElementAt(2);

        // Candles close at 16:00 and 20:00 UTC on 31 March. India's year turned at 18:30 UTC between them.
        Assert.Equal(new DateTimeOffset(2023, 3, 31, 20, 0, 0, TimeSpan.Zero), third.EventTime.ToDateTimeOffset());
        Assert.Equal(305.76m, strategy.Ledger.PaidOut);
    }

    [Fact]
    public void A_restart_in_the_middle_changes_nothing()
    {
        // Waves of 28 candles that rise and fall by 10 a candle, across a 1 April. Cut just after a sale in the middle.
        decimal[] closes = [.. Enumerable.Range(0, 400).Select(i => 200m + (10m * Math.Min(i % 28, 28 - (i % 28))) + (i % 5))];
        DateTimeOffset start = new(2023, 3, 1, 0, 0, 0, TimeSpan.Zero);
        List<IData> candles = Candles(start, closes);

        TaxJarStrategy whole = new(Config(period: 10));
        using BacktestEngine uninterrupted = Engine(whole, candles, 100_000m);
        uninterrupted.Run();
        UnixNanos sale = uninterrupted.GetResult().Positions.Select(p => p.TsClosed).OfType<UnixNanos>()
            .First(t => t > candles[150].CreatedTime);
        int cut = candles.FindIndex(c => c.CreatedTime > sale);

        TaxJarStrategy first = new(Config(period: 10));
        using BacktestEngine before = Engine(first, candles[..cut], 100_000m);
        before.Run();
        Assert.Empty(before.Cache.PositionsOpen());
        Assert.True(first.Ledger.Jar > 0m);
        IDictionary<string, byte[]> saved = first.Save();

        TaxJarStrategy second = new(Config(period: 10));
        using BacktestEngine after = Engine(second, candles[cut..], Cash(before));
        after.Cache.SaveRuntimeModuleState(second.RuntimeModuleId, saved);
        second.Load();
        after.Run();

        Assert.NotEqual(0m, whole.Ledger.PaidOut);
        Assert.Equal(whole.Ledger.PaidOut, second.Ledger.PaidOut);
        Assert.Equal(whole.Ledger.Jar, second.Ledger.Jar);
        Assert.Equal(whole.Ledger.YearProfit, second.Ledger.YearProfit);
        Assert.Equal(Cash(uninterrupted), Cash(after));
    }
}
