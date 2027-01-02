using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Sireadell.PaidToWait.Tool;

namespace Sireadell.PaidToWait.Tests;

/// <summary>
/// Made-up BTC with two futures, delivered on 27 March and 26 June 2020, and a trend of three days, so that a few days of
/// candles say in or out as a test wants. Day 0 is 1 March.
/// </summary>
internal static class Market
{
    public static readonly DateOnly First = new(2020, 3, 1);
    public static readonly CryptoFuture March = Markets.Future("BTC", new DateOnly(2020, 3, 27));
    public static readonly CryptoFuture June = Markets.Future("BTC", new DateOnly(2020, 6, 26));
    public static readonly CryptoFuture September = Markets.Future("BTC", new DateOnly(2020, 9, 25));
    public static readonly CryptoPerpetual Perp = Markets.Perp("BTC");
    public static readonly CurrencyPair Spot = Markets.Spot("BTC");

    /// <summary>Full hours since 1 March.</summary>
    public static long At(int day, int hour = 0) => Markets.At(First) + (day * Markets.Day) + (hour * Markets.Hour);

    /// <summary>
    /// Hourly candles of spot and the futures. <paramref name="price"/> gives the spot price at the end of an hour counted
    /// from 1 March. A future costs 10 % a year more than spot until its delivery and has no candle after it.
    /// </summary>
    /// <param name="days">Days of candles.</param>
    /// <param name="price">Spot price at the end of each hour.</param>
    /// <param name="volume">Volume of a future's candle, in contracts. Null leaves the candle out.</param>
    /// <param name="futures">March and June when left out.</param>
    public static List<IData> Hours(int days, Func<int, decimal> price, Func<Instrument, int, decimal?>? volume = null, params Instrument[] futures)
    {
        List<IData> data = [];
        for (int hour = 1; hour <= days * 24; hour++)
        {
            data.Add(Sample.Candle(Spot, At(0, hour), price(hour - 1), price(hour)));
            foreach (Instrument future in futures.Length == 0 ? [March, June] : futures)
            {
                decimal left = future is CryptoFuture dated ? (dated.Expiration.Value - At(0, hour)) / (365m * Markets.Day) : 0m;
                if (left < 0m || (volume is null ? 1_000_000m : volume(future, hour)) is not { } size)
                {
                    continue;
                }

                decimal over = 1m + (0.10m * left);
                data.Add(Sample.Candle(future, At(0, hour), price(hour - 1) * over, price(hour) * over, size));
            }
        }

        return data;
    }

    /// <summary>A price that gives these daily answers: a day of 'u' ends above the average of three days, one of 'd' below it.</summary>
    public static Func<int, decimal> Days(string answers)
    {
        decimal[] close = new decimal[answers.Length + 1];
        close[0] = 40_000m;
        for (int day = 1; day < close.Length; day++)
        {
            close[day] = close[day - 1] * (answers[day - 1] == 'u' ? 1.01m : 0.99m);
        }

        return hour => close[Math.Min((hour + 23) / 24, answers.Length)];
    }

    public static PaidToWaitConfig Config(WaitingPlace wait = WaitingPlace.Quarterly) => new()
    {
        StrategyId = new StrategyId("Wait-T"),
        Coins = ["BTC"],
        Wait = wait,
        TrendDays = 3,
        TradeFrom = First.AddDays(3),
        StartCoins = wait == WaitingPlace.Usdt ? [10m] : [],
    };

    public static BacktestEngine Engine(IEnumerable<IData> data, PaidToWaitStrategy strategy, IEnumerable<Instrument>? instruments = null, bool cash = false, decimal? fee = null, params Money[] start)
    {
        BacktestEngine engine = new(new BacktestEngineConfig());
        // A cash account takes spot markets only.
        foreach (Instrument instrument in (instruments ?? [Spot, March, June, September, Perp]).Where(i => !cash || i is CurrencyPair))
        {
            engine.AddInstrument(instrument);
        }

        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Markets.Venue,
            AccountType = cash ? AccountType.Cash : AccountType.Margin,
            DefaultLeverage = cash ? 1m : 5m,
            FeeModel = fee is { } rate ? new RateFeeModel(rate, rate) : null,
            StartingBalances = start.Length > 0 ? start : cash ? [new Money(420_000m, Currencies.USDT)] : [new Money(10m, Currencies.BTC)],
        });
        engine.AddData(data);
        engine.AddStrategy(strategy);
        return engine;
    }

    public static BacktestResult Run(IEnumerable<IData> data, PaidToWaitConfig? config = null)
    {
        config ??= Config();
        using BacktestEngine engine = Engine(data, new PaidToWaitStrategy(config), cash: config.Wait == WaitingPlace.Usdt);
        engine.Run();
        BacktestResult result = engine.GetResult();
        Assert.Empty(result.FaultedStrategies);
        return result;
    }

    /// <summary>Contracts, or coins, held in a market at a time. Short is below zero.</summary>
    public static decimal Held(BacktestResult result, Instrument market, long until = long.MaxValue) => result.Fills
        .Where(f => f.MarketKey == market.Id && f.EventTime.Value <= until).Sum(f => f.Side == OrderSide.Buy ? f.LastQty.Value : -f.LastQty.Value);

    public static string Print(BacktestResult result) =>
        string.Join('|', result.Fills.Select(f => $"{f.EventTime.Value}:{f.MarketKey.Symbol}:{f.Side}:{f.LastQty}:{f.LastPx}"));
}
