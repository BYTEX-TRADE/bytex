using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Xunit;

namespace Astrorehan.DominanceGamma.Tests;

/// <summary>Runs the strategy in the Engine on a made-up index of two coins, 70% C1 and 30% C2. A test can swap the two weights.</summary>
public sealed class StrategyTests
{
    private const int FirstDay = 11;
    private const string Index = "BTCDOMUSDT";
    private static readonly SamplingRule Hourly = CandleSeries.Parse("bx-candle:v2/X/X/hour/1/last/provider").Spec;

    private static readonly DominanceGammaConfig Config = new()
    {
        StrategyId = new StrategyId("DOMGAMMA-001"),
        FirstDay = new DateOnly(1970, 1, 1).AddDays(FirstDay),
        FitHours = 200,
        FitNeeded = 0.95,
        TurnoverDays = 5,
        TurnoverNeeded = 5,
    };

    private static decimal Round(double value) => Math.Round((decimal)value, 4);

    /// <summary>Close of the hour that ends at <paramref name="hour"/>, which is also the open of the next.</summary>
    private static decimal[] Prices(int hour, int rewriteFrom = int.MaxValue, int swapFrom = int.MaxValue)
    {
        double Coin(int i, int h) => IndexWeightsTests.Price(i, h) * (h > rewriteFrom ? 1.3 + (0.1 * i) : 1d);
        double level = 1000d;
        for (int h = 1; h <= hour; h++)
        {
            double btc = Coin(0, h) / Coin(0, h - 1);
            double first = h > swapFrom ? 0.3 : 0.7;
            level *= (first * btc / (Coin(1, h) / Coin(1, h - 1))) + ((1d - first) * btc / (Coin(2, h) / Coin(2, h - 1)));
        }

        return [Round(level), Round(Coin(0, hour)), Round(Coin(1, hour)), Round(Coin(2, hour))];
    }

    private static readonly string[] Symbols = [Index, "BTCUSDT", "C1USDT", "C2USDT"];

    private static BacktestResult Run(int days, DominanceGammaConfig? config = null, int rewriteFrom = int.MaxValue, int swapFrom = int.MaxValue, int delistHour = int.MaxValue, decimal indexVolume = 1_000_000m, decimal firstVolume = 1_000_000m)
    {
        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "dominance-gamma-test" });
        List<IData> data = [];
        decimal[][] prices = [.. Enumerable.Range(0, (days * 24) + 1).Select(h => Prices(h, rewriteFrom, swapFrom))];
        for (int i = 0; i < Symbols.Length; i++)
        {
            CryptoPerpetual perpetual = Contract($"bx-market:v2/BINANCE/{Symbols[i]}");
            engine.AddInstrument(perpetual);
            for (int hour = 1; hour <= days * 24 && (i != 3 || hour <= delistHour); hour++)
            {
                data.Add(Candle(perpetual.Id, hour, prices[hour - 1][i], prices[hour][i], i switch { 0 => indexVolume, 2 => firstVolume, _ => 1_000_000m }));
            }
        }

        CryptoPerpetual published = Contract("bx-market:v2/INDEX/BTCDOM");
        engine.AddInstrument(published);
        data.AddRange(Enumerable.Range(1, days * 24).Select(IData (hour) => Candle(published.Id, hour, prices[hour - 1][0], prices[hour][0])));
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = new Venue("BINANCE"),
            AccountType = AccountType.Margin,
            StartingBalances = [new Money(100_000m, Currencies.USDT)],
            DefaultLeverage = 20m,
        });
        engine.AddVenue(new SimulatedVenueConfig { Venue = new Venue("INDEX"), AccountType = AccountType.Margin });
        engine.AddData(data.OrderBy(x => x.CreatedTime));
        engine.AddStrategy(new DominanceGammaStrategy(config ?? Config));
        engine.Run();
        return engine.GetResult();
    }

    private static Bar Candle(MarketKey key, int endHour, decimal open, decimal close, decimal volume = 1_000_000m)
    {
        UnixNanos end = new(endHour * UnixNanos.NanosPerHour);
        return new Bar(new CandleSeries(key, Hourly), P(open), P(Math.Max(open, close) + 0.5m), P(Math.Min(open, close) - 0.5m), P(close), new Quantity(volume, 3), end, end);
    }

    private static Price P(decimal value) => new(value, 4);

    private static CryptoPerpetual Contract(string id) => new(new InstrumentSpec
    {
        Id = MarketKey.Parse(id),
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Swap,
        BaseCurrency = Currencies.BTC,
        QuoteCurrency = Currencies.USDT,
        SettlementCurrency = Currencies.USDT,
        PricePrecision = 4,
        SizePrecision = 3,
        PriceIncrement = new Price(0.0001m, 4),
        SizeIncrement = new Quantity(0.001m, 3),
        MarginInit = 0.10m,
        MarginMaint = 0.05m,
    });

    private static decimal Signed(FillReportRow x) => x.Side == OrderSide.Buy ? x.LastQty.Value : -x.LastQty.Value;

    private static string Text(FillReportRow x) => $"{x.EventTime} {x.MarketKey} {x.Side} {x.LastQty} {x.LastPx}";

    [Fact]
    public void Buys_the_index_and_hedges_it_with_what_it_holds()
    {
        BacktestResult result = Run(days: FirstDay + 1);

        Dictionary<string, decimal> value = result.Fills.ToDictionary(x => x.MarketKey.Symbol.Value, x => Signed(x) * x.LastPx.Value);
        Assert.Equal(4, value.Count);
        Assert.InRange(value[Index], 99_900m, 100_100m);
        Assert.InRange(value["C1USDT"], 69_800m, 70_200m);
        Assert.InRange(value["C2USDT"], 29_800m, 30_200m);
        Assert.InRange(value["BTCUSDT"], -100_200m, -99_800m);
    }

    [Fact]
    public void The_index_fills_at_one_in_the_morning_and_its_hedge_an_hour_later()
    {
        BacktestResult result = Run(days: FirstDay + 1);

        decimal[] one = Prices((FirstDay * 24) + 1);
        decimal[] two = Prices((FirstDay * 24) + 2);
        Assert.All(result.Fills, x =>
        {
            int i = Array.IndexOf(Symbols, x.MarketKey.Symbol.Value);
            Assert.Equal(i == 0 ? one[i] : two[i], x.LastPx.Value);
        });
    }

    [Fact]
    public void A_leg_inside_its_band_is_left_alone()
    {
        int narrow = Run(days: FirstDay + 6, Config with { Band = 0m }).Fills.Count;
        int usual = Run(days: FirstDay + 6, Config with { Band = 0.04m }).Fills.Count;
        int wide = Run(days: FirstDay + 6, Config with { Band = 0.9m }).Fills.Count;

        Assert.Equal(4, wide);
        Assert.InRange(usual, wide + 1, narrow - 1);
    }

    [Fact]
    public void Small_legs_have_the_band_of_a_larger_one()
    {
        int without = Run(days: FirstDay + 6, Config with { Band = 0.04m, BandFloor = 0m }).Fills.Count;
        int with = Run(days: FirstDay + 6, Config with { Band = 0.04m, BandFloor = 1m }).Fills.Count;

        Assert.True(with < without);
    }

    [Fact]
    public void The_hedge_follows_when_the_index_changes_its_weights()
    {
        // The weights are swapped on the first day. The second fit, ten days later, sees only hours after that.
        BacktestResult result = Run(days: FirstDay + 11, Config with { FitEveryDays = 10, Band = 0m }, swapFrom: FirstDay * 24);

        decimal Held(string symbol) => result.Fills.Where(x => x.MarketKey.Symbol.Value == symbol).Sum(Signed);
        decimal[] price = Prices(((FirstDay + 10) * 24) + 1, swapFrom: FirstDay * 24);
        decimal first = Held("C1USDT") * price[2];
        decimal second = Held("C2USDT") * price[3];
        Assert.InRange(first / (first + second), 0.29m, 0.31m);
    }

    [Theory]
    [InlineData(2_000_000, "C1USDT")]
    [InlineData(500_000, "C2USDT")]
    public void The_most_traded_coin_is_the_candidate(int firstVolume, string expected)
    {
        // The two prices are never a factor of 1.5 apart, so the volume decides.
        BacktestResult result = Run(days: FirstDay + 1, Config with { Candidates = 1 }, firstVolume: firstVolume);

        Assert.Equal(["BTCUSDT", expected], result.Fills.Select(x => x.MarketKey.Symbol.Value).Where(x => x != Index).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void The_size_follows_equity_with_open_profits()
    {
        // BTC jumps by 30%, C1 by 40% and C2 by 50% in the first evening. Nothing has been closed when the next order is sized.
        const int Jump = (FirstDay * 24) + 18;
        const int Next = ((FirstDay + 1) * 24) + 1;
        BacktestResult result = Run(days: FirstDay + 2, Config with { Band = 0m }, rewriteFrom: Jump);

        decimal[] price = Prices(Next, Jump);
        decimal Value(FillReportRow x) => Signed(x) * price[Array.IndexOf(Symbols, x.MarketKey.Symbol.Value)];
        decimal equity = 100_000m + result.Fills.Sum(x => Value(x) - (Signed(x) * x.LastPx.Value));
        Assert.NotInRange(equity, 97_000m, 103_000m);
        Assert.InRange(result.Fills.Where(x => x.MarketKey.Symbol.Value == Index).Sum(Value), equity * 0.999m, equity * 1.001m);
    }

    [Fact]
    public void Rewriting_the_future_changes_no_earlier_fill()
    {
        // Everything after the open that starts hour 361 is replaced. That is the fill of day 15's decision.
        const int Cut = (15 * 24) + 1;
        static bool Before(FillReportRow x) => x.EventTime.Value <= (Cut + 1) * UnixNanos.NanosPerHour;
        DominanceGammaConfig config = Config with { FitEveryDays = 1, Band = 0m };

        BacktestResult known = Run(days: 18, config);
        BacktestResult rewritten = Run(days: 18, config, rewriteFrom: Cut);

        Assert.Contains(known.Fills, Before);
        Assert.Equal(known.Fills.Where(Before).Select(Text), rewritten.Fills.Where(Before).Select(Text));
        Assert.NotEqual(known.Fills.Select(Text), rewritten.Fills.Select(Text));
    }

    [Fact]
    public void Everything_is_closed_on_the_last_day()
    {
        BacktestResult result = Run(days: 16, Config with { LastDay = new DateOnly(1970, 1, 1).AddDays(14) });

        Assert.All(result.Fills.GroupBy(x => x.MarketKey), x => Assert.Equal(0m, x.Sum(Signed)));
        Assert.Equal(14, result.Fills[^1].EventTime.Value / UnixNanos.NanosPerDay);
    }

    [Fact]
    public void A_delisted_coin_is_closed()
    {
        BacktestResult result = Run(days: 18, delistHour: (13 * 24) + 5);

        Assert.Equal(0m, result.Fills.Where(x => x.MarketKey.Symbol.Value == "C2USDT").Sum(Signed));
    }

    [Fact]
    public void The_hedge_waits_for_a_thinly_traded_index()
    {
        // About 100 units are wanted. A candle of 300 lets a tenth, 30, of them through every hour.
        BacktestResult result = Run(days: FirstDay + 1, indexVolume: 300m);

        decimal index = 0m;
        decimal btc = 0m;
        List<decimal> steps = [];
        foreach (IGrouping<long, FillReportRow> hour in result.Fills.GroupBy(x => x.EventTime.Value))
        {
            // The hedge of this hour answers to the index position of the hour before.
            decimal before = index;
            index += hour.Where(x => x.MarketKey.Symbol.Value == Index).Sum(x => Signed(x) * x.LastPx.Value);
            btc += hour.Where(x => x.MarketKey.Symbol.Value == "BTCUSDT").Sum(x => Signed(x) * x.LastPx.Value);
            Assert.InRange(-btc, before * 0.95m, (before / 0.8m * 1.05m) + 1m);
            steps.Add(index);
        }

        Assert.True(steps.Count >= 4);
        Assert.InRange(index, 95_000m, 105_000m);
        Assert.InRange(btc, -105_000m, -95_000m);
    }

    [Fact]
    public void Two_runs_are_identical()
    {
        string[] first = [.. Run(days: 16).Fills.Select(Text)];

        Assert.NotEmpty(first);
        Assert.Equal(first, Run(days: 16).Fills.Select(Text));
    }
}
