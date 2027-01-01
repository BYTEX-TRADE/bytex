using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Xunit;

namespace Astrorehan.ThinBook.Tests;

/// <summary>Runs the strategy in the Engine on made-up coins at 100 dollars. A test pushes the coin-margined contract away in some minutes.</summary>
public sealed class StrategyTests
{
    private const int Push = 60;
    private static readonly SamplingRule Minutes = CandleSeries.Parse("bx-candle:v2/X/X/minute/1/last/provider").Spec;

    private static readonly ThinBookConfig Config = new()
    {
        StrategyId = new StrategyId("THINBOOK-001"),
        Venues = ["BINANCE"],
        CoinMarginedSuffixes = ["USD_PERP"],
        MedianMinutes = 30,
        MedianNeeded = 30,
    };

    /// <summary>Price of the coin-margined contract at the end of a minute, and the coins it traded in it.</summary>
    private delegate (decimal Price, decimal Volume) Thin(int minute);

    private static Thin Pushed(decimal price, int until, decimal volume = 1_000m) => minute => (minute >= Push && minute < until ? price : 100m, volume);

    private static BacktestResult Run(ThinBookConfig config, params Thin[] coins)
    {
        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "thin-book-test" });
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = new Venue("BINANCE"),
            AccountType = AccountType.Margin,
            StartingBalances = [new Money(10_000m, Currencies.USDT)],
            DefaultLeverage = 10m,
        });
        List<IData> data = [];
        for (int i = 0; i < coins.Length; i++)
        {
            CryptoPerpetual thin = Contract($"C{i}USD_PERP");
            CryptoPerpetual deep = Contract($"C{i}USDT");
            engine.AddInstrument(thin);
            engine.AddInstrument(deep);
            for (int minute = 1; minute <= 200; minute++)
            {
                (decimal close, decimal volume) = coins[i](minute);
                data.Add(Candle(thin.Id, minute, coins[i](minute - 1).Price, close, volume));
                data.Add(Candle(deep.Id, minute, 100m, 100m, 1_000m));
            }
        }

        engine.AddData(data.OrderBy(x => x.CreatedTime));
        engine.AddStrategy(new ThinBookStrategy(config));
        engine.Run();
        return engine.GetResult();
    }

    private static Bar Candle(MarketKey key, int endMinute, decimal open, decimal close, decimal volume)
    {
        UnixNanos end = new(endMinute * UnixNanos.NanosPerMinute);
        return new Bar(new CandleSeries(key, Minutes), P(open), P(Math.Max(open, close)), P(Math.Min(open, close)), P(close), new Quantity(volume, 3), end, end);
    }

    private static Price P(decimal value) => new(value, 2);

    private static CryptoPerpetual Contract(string symbol) => new(new InstrumentSpec
    {
        Id = MarketKey.Parse($"bx-market:v2/BINANCE/{symbol}"),
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Swap,
        BaseCurrency = Currencies.BTC,
        QuoteCurrency = Currencies.USDT,
        SettlementCurrency = Currencies.USDT,
        PricePrecision = 2,
        SizePrecision = 3,
        PriceIncrement = new Price(0.01m, 2),
        SizeIncrement = new Quantity(0.001m, 3),
        MarginInit = 0.10m,
        MarginMaint = 0.05m,
    });

    private static (string Symbol, long Minute, decimal Size, decimal Price) Fill(FillReportRow x) =>
        (x.MarketKey.Symbol.Value, x.EventTime.Value / UnixNanos.NanosPerMinute, x.Side == OrderSide.Buy ? x.LastQty.Value : -x.LastQty.Value, x.LastPx.Value);

    private static List<(string Symbol, long Minute, decimal Size, decimal Price)> Fills(ThinBookConfig config, params Thin[] coins) =>
        [.. Run(config, coins).Fills.Select(Fill).OrderBy(x => x.Minute).ThenBy(x => x.Symbol, StringComparer.Ordinal)];

    [Theory]
    [InlineData(97, 1)]
    [InlineData(103, -1)]
    public void Buys_the_cheap_contract_and_sells_the_dear_one_until_they_meet(int price, int side)
    {
        // Seen when minute 60 ends, filled at the opening price of the next candle, which ends at 61. Back to normal when minute 70 ends.
        decimal size = side * Math.Round(1_000m / price, 3, MidpointRounding.ToZero);
        Assert.Equal(
            [
                ("C0USDT", Push + 1, -side * 10m, 100m),
                ("C0USD_PERP", Push + 1, size, price),
                ("C0USDT", 71, side * 10m, 100m),
                ("C0USD_PERP", 71, -size, 100m),
            ],
            Fills(Config, Pushed(price, until: 70)));
    }

    [Theory]
    [InlineData(98.6, 1_000)]
    [InlineData(97, 200)]
    public void A_small_gap_or_a_quiet_minute_opens_nothing(double price, int volume) =>
        Assert.Empty(Fills(Config, Pushed((decimal)price, until: 70, volume)));

    [Fact]
    public void A_gap_that_has_become_normal_is_no_signal()
    {
        // The contract stays 3% away. The trade ends when half of the 30 minutes before have the new gap, and no other follows.
        var fills = Fills(Config, Pushed(97m, until: int.MaxValue));

        Assert.Equal(4, fills.Count);
        Assert.Equal(Push + 16, fills[^1].Minute, 2d);
    }

    [Fact]
    public void Time_ends_a_trade()
    {
        var fills = Fills(Config with { MaximumMinutes = 5 }, Pushed(97m, until: 64), Pushed(97m, until: 70));

        Assert.Equal(65, fills.Last(x => x.Symbol == "C0USDT").Minute);
        Assert.Equal(67, fills.Where(x => x.Symbol == "C1USDT").ElementAt(1).Minute);
    }

    [Fact]
    public void The_widest_gaps_get_the_free_places()
    {
        var fills = Fills(Config with { MaximumTrades = 2 }, Pushed(97m, until: 70), Pushed(95m, until: 70), Pushed(96m, until: 70));

        Assert.Equal(["C1USDT", "C2USDT"], fills.Select(x => x.Symbol).Where(x => x.EndsWith("USDT", StringComparison.Ordinal)).Distinct().Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_leg_filled_in_part_is_completed()
    {
        // A tenth of 40 coins is 4 a minute, and about 10.3 are wanted. The signal itself needs more turnover than that.
        var fills = Fills(Config, minute => (minute is >= Push and < 90 ? 97m : 100m, minute <= Push ? 1_000m : 40m));

        decimal[] steps = [.. fills.Where(x => x.Symbol == "C0USD_PERP").Select(x => x.Size)];
        Assert.Equal([4m, 4m, 2.309m, -4m, -4m, -2.309m], steps);
        Assert.Equal(0m, fills.Where(x => x.Symbol == "C0USDT").Sum(x => x.Size));
    }

    [Fact]
    public void A_leg_that_cannot_be_closed_is_tried_until_it_is()
    {
        // Nothing trades in the coin-margined contract from minute 66 to 100. The other leg is closed at once.
        var fills = Fills(Config, minute => (minute is >= Push and < 70 ? 97m : 100m, minute is > 65 and <= 100 ? 0m : 1_000m));

        Assert.Equal(
            [("C0USDT", 61), ("C0USD_PERP", 61), ("C0USDT", 71), ("C0USD_PERP", 101)],
            fills.Select(x => (x.Symbol, (int)x.Minute)));
        Assert.Equal(0m, fills.Where(x => x.Symbol == "C0USD_PERP").Sum(x => x.Size));
    }

    [Fact]
    public void A_skipped_day_opens_nothing_on_that_exchange()
    {
        Assert.Empty(Fills(Config with { SkipDays = ["BINANCE 1970-01-01"] }, Pushed(97m, until: 70)));
        Assert.NotEmpty(Fills(Config with { SkipDays = ["BYBIT 1970-01-01", "BINANCE 1970-01-02"] }, Pushed(97m, until: 70)));
    }

    [Fact]
    public void Rewriting_the_future_changes_no_earlier_fill()
    {
        static Thin Wave(int rewriteFrom) => minute => (100m + Math.Round((decimal)(4d * Math.Sin(minute * (minute < rewriteFrom ? 0.31 : 0.47))), 2), 1_000m);
        const int Cut = 120;

        var known = Fills(Config, Wave(int.MaxValue));
        var rewritten = Fills(Config, Wave(Cut));

        // A fill at the end of minute 120 was decided at 119 and has the price of 119.
        Assert.True(known.Count(x => x.Minute <= Cut) > 4);
        Assert.Equal(known.Where(x => x.Minute <= Cut), rewritten.Where(x => x.Minute <= Cut));
        Assert.NotEqual(known, rewritten);
    }
}
