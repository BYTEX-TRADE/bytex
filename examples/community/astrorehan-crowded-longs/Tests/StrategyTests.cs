using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Xunit;

namespace Astrorehan.CrowdedLongs.Tests;

/// <summary>Runs the strategy in the Engine on 20 made-up coins. Coin 00 gathers longs, coin 19 loses them.</summary>
public sealed class StrategyTests
{
    private const int Coins = 20;
    private const int FirstDecisionDay = 10;
    private static readonly SamplingRule Hourly = CandleSeries.Parse("bx-candle:v2/X/X/hour/1/last/provider").Spec;
    private static readonly SamplingRule Daily = CandleSeries.Parse("bx-candle:v2/X/X/day/1/last/provider").Spec;

    private static readonly CrowdedLongsConfig Config = new()
    {
        StrategyId = new StrategyId("CROWDED-001"),
        FirstDay = new DateOnly(1970, 1, 1).AddDays(FirstDecisionDay),
        UniverseSize = Coins,
        UniverseDays = 5,
        PerSide = 2,
        RecentDays = 2,
        RecentNeeded = 2,
        BaselineDays = 8,
        BaselineNeeded = 5,
        VolatilityDays = 5,
        VolatilityNeeded = 5,
        HoldingDays = 3,
    };

    private static string Symbol(int coin) => $"C{coin:00}USDT";

    /// <summary>Price at the start of an hour. It moves a little and never repeats, so a fill price names its hour.</summary>
    private static decimal PriceAt(int coin, int hour, int rewriteFrom) =>
        100m + (hour * 0.01m) + ((hour * (coin + 3) % 7) * 0.1m) + (hour > rewriteFrom ? 25m + (coin * hour % 5) : 0m);

    private static BacktestResult Run(int days, int rewriteFrom = int.MaxValue, int delistHour = int.MaxValue)
    {
        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "crowded-longs-test" });
        List<IData> data = [];
        for (int coin = 0; coin < Coins; coin++)
        {
            CryptoPerpetual perpetual = Contract($"bx-market:v2/BINANCE/{Symbol(coin)}", 2, 3);
            engine.AddInstrument(perpetual);
            for (int hour = 0; hour < days * 24 && (coin != 0 || hour < delistHour); hour++)
            {
                decimal open = PriceAt(coin, hour, rewriteFrom);
                decimal close = PriceAt(coin, hour + 1, rewriteFrom);
                UnixNanos end = new((hour + 1) * UnixNanos.NanosPerHour);
                if (end.Value % UnixNanos.NanosPerDay == 0)
                {
                    decimal first = PriceAt(coin, hour - 23, rewriteFrom);
                    data.Add(new Bar(new CandleSeries(perpetual.Id, Daily), P(first, 2), P(Math.Max(first, close) + 2m, 2), P(Math.Min(first, close) - 2m, 2), P(close, 2), new Quantity(2_400_000m, 3), end, end));
                }

                data.Add(new Bar(new CandleSeries(perpetual.Id, Hourly), P(open, 2), P(Math.Max(open, close) + 1m, 2), P(Math.Min(open, close) - 1m, 2), P(close, 2), new Quantity(100_000m, 3), end, end));
            }

            CryptoPerpetual crowd = Contract($"bx-market:v2/CROWD/{Symbol(coin)}", 8, 0);
            engine.AddInstrument(crowd);
            for (int day = 1; day <= days; day++)
            {
                decimal ratio = 1m + ((9.5m - coin) * 0.004m * day) + (day * 24 > rewriteFrom ? coin * 0.5m : 0m);
                UnixNanos read = new(day * UnixNanos.NanosPerDay);
                data.Add(new Bar(new CandleSeries(crowd.Id, Daily), P(ratio, 8), P(ratio, 8), P(ratio, 8), P(ratio, 8), new Quantity(0m, 0), read, read));
            }
        }

        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = new Venue("BINANCE"),
            AccountType = AccountType.Margin,
            StartingBalances = [new Money(100_000m, Currencies.USDT)],
            DefaultLeverage = 2m,
        });
        engine.AddVenue(new SimulatedVenueConfig { Venue = new Venue("CROWD"), AccountType = AccountType.Margin });
        engine.AddData(data.OrderBy(x => x.CreatedTime));
        engine.AddStrategy(new CrowdedLongsStrategy(Config));
        engine.Run();
        return engine.GetResult();
    }

    private static Price P(decimal value, byte precision) => new(value, precision);

    private static CryptoPerpetual Contract(string id, byte pricePrecision, byte sizePrecision) => new(new InstrumentSpec
    {
        Id = MarketKey.Parse(id),
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Swap,
        BaseCurrency = Currencies.BTC,
        QuoteCurrency = Currencies.USDT,
        SettlementCurrency = Currencies.USDT,
        PricePrecision = pricePrecision,
        SizePrecision = sizePrecision,
        PriceIncrement = new Price(new decimal(1, 0, 0, false, pricePrecision), pricePrecision),
        SizeIncrement = new Quantity(new decimal(1, 0, 0, false, sizePrecision), sizePrecision),
        MarginInit = 0.10m,
        MarginMaint = 0.05m,
    });

    [Fact]
    public void Crowded_coins_are_sold_short_and_abandoned_ones_bought_in_equal_amounts()
    {
        BacktestResult result = Run(days: 12);

        Assert.Equal([Symbol(0), Symbol(1), Symbol(18), Symbol(19)], result.Fills.Select(x => x.MarketKey.Symbol.Value).Distinct().Order());
        Assert.All(result.Fills, x => Assert.Equal(string.CompareOrdinal(x.MarketKey.Symbol.Value, Symbol(9)) < 0 ? OrderSide.Sell : OrderSide.Buy, x.Side));
        decimal bought = result.Fills.Where(x => x.Side == OrderSide.Buy).Sum(x => x.LastQty.Value * x.LastPx.Value);
        decimal sold = result.Fills.Where(x => x.Side == OrderSide.Sell).Sum(x => x.LastQty.Value * x.LastPx.Value);
        // One of three slices, 35% of 100,000 a side. Prices move by less than 1% between the decision and the fill.
        Assert.InRange(bought, 11_500m, 11_800m);
        Assert.InRange(sold, 11_500m, 11_800m);
    }

    [Fact]
    public void Orders_fill_at_the_price_of_one_in_the_morning()
    {
        BacktestResult result = Run(days: 12);

        Assert.Equal(4, result.Fills.Count);
        int hour = ((FirstDecisionDay + 1) * 24) + 1;
        Assert.All(result.Fills, x => Assert.Equal(PriceAt(int.Parse(x.MarketKey.Symbol.Value[1..3]), hour, int.MaxValue), x.LastPx.Value));
    }

    [Fact]
    public void Rewriting_the_future_changes_no_earlier_fill()
    {
        // Everything after the open that starts hour 385 is replaced. That hour is the first after day 16's decision.
        const int Cut = (16 * 24) + 1;
        static bool Before(FillReportRow x) => x.EventTime.Value <= (Cut + 1) * UnixNanos.NanosPerHour;

        BacktestResult known = Run(days: 20);
        BacktestResult rewritten = Run(days: 20, rewriteFrom: Cut);

        Assert.Contains(known.Fills, Before);
        Assert.Equal(known.Fills.Where(Before).Select(Text), rewritten.Fills.Where(Before).Select(Text));
        Assert.NotEqual(known.Fills.Select(Text), rewritten.Fills.Select(Text));

        static string Text(FillReportRow x) => $"{x.EventTime} {x.MarketKey} {x.Side} {x.LastQty} {x.LastPx}";
    }

    [Fact]
    public void A_delisted_coin_is_closed_inside_its_last_candle()
    {
        const int LastHour = (14 * 24) + 12;

        BacktestResult result = Run(days: 18, delistHour: LastHour);

        FillReportRow[] fills = [.. result.Fills.Where(x => x.MarketKey.Symbol.Value == Symbol(0))];
        Assert.Equal(0m, fills.Sum(x => x.Side == OrderSide.Buy ? x.LastQty.Value : -x.LastQty.Value));
        Assert.Equal(15, fills[^1].EventTime.Value / UnixNanos.NanosPerDay);
        // A plain market order fills somewhere in the last candle, better or worse than its close.
        decimal lastClose = PriceAt(0, LastHour, int.MaxValue);
        Assert.InRange(fills[^1].LastPx.Value, lastClose - 2m, lastClose + 2m);
    }

    [Fact]
    public void Two_runs_are_identical()
    {
        string[] first = Fills();

        Assert.NotEmpty(first);
        Assert.Equal(first, Fills());

        static string[] Fills() => [.. Run(days: 16).Fills.Select(x => x.ToString())];
    }
}
