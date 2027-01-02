using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;
using Sireadell.ThreeTimesHindsight.Tool;

namespace Sireadell.ThreeTimesHindsight.Tests;

/// <summary>Candles and payments written by hand for BTC, and a run over them.</summary>
internal static class Market
{
    public static long At(int hour) => Sample.Start + (hour * Sample.Hour);

    /// <summary>
    /// Hourly candles of both legs at one price, and a payment every eight hours. <paramref name="volume"/> is that of
    /// the perpetual's candles.
    /// </summary>
    public static List<IData> Hours(decimal[] rates, Func<int, decimal>? price = null, Func<int, decimal>? volume = null)
    {
        price ??= _ => 50_000m;
        List<IData> data = [];
        for (int hour = 1; hour <= rates.Length * 8; hour++)
        {
            if (hour % 8 == 0)
            {
                data.Add(new FundingRateUpdate(Coins.PerpKey("BTC"), rates[(hour / 8) - 1], null, new UnixNanos(At(hour)), new UnixNanos(At(hour))));
            }

            data.Add(Sample.Candle(Coins.Spot("BTC"), At(hour), price(hour - 1), price(hour)));
            data.Add(Sample.Candle(Coins.Perp("BTC"), At(hour), price(hour - 1), price(hour), volume?.Invoke(hour) ?? 1_000_000m));
        }

        return data;
    }

    public static HindsightConfig Config(params string[] coins) => new()
    {
        StrategyId = new StrategyId("Hindsight-T"),
        Coins = coins.Length == 0 ? ["BTC"] : coins,
    };

    public static BacktestEngine Engine(IEnumerable<IData> data, HindsightStrategy strategy, params string[] coins)
    {
        BacktestEngine engine = new(new BacktestEngineConfig());
        foreach (string code in coins.Length == 0 ? ["BTC"] : coins)
        {
            engine.AddInstrument(Coins.Spot(code));
            engine.AddInstrument(Coins.Perp(code));
        }

        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Coins.Venue,
            AccountType = AccountType.Margin,
            DefaultLeverage = 4m,
            StartingBalances = [new Money(100_000m, Currencies.USDT)],
        });
        engine.AddData(data);
        engine.AddStrategy(strategy);
        return engine;
    }

    public static BacktestResult Run(IEnumerable<IData> data, HindsightConfig? config = null)
    {
        config ??= Config();
        using BacktestEngine engine = Engine(data, new HindsightStrategy(config), [.. config.Coins]);
        engine.Run();
        BacktestResult result = engine.GetResult();
        Assert.Empty(result.FaultedStrategies);
        return result;
    }

    public static decimal[] Rates(params (int Times, decimal Rate)[] spells) => [.. spells.SelectMany(s => Enumerable.Repeat(s.Rate, s.Times))];

    public static decimal Held(BacktestResult result, MarketKey market, long until = long.MaxValue) => result.Fills
        .Where(f => f.MarketKey == market && f.EventTime.Value <= until).Sum(f => f.Side == OrderSide.Buy ? f.LastQty.Value : -f.LastQty.Value);

    public static string Print(BacktestResult result) =>
        string.Join('|', result.Fills.Select(f => $"{f.EventTime.Value}:{f.MarketKey}:{f.Side}:{f.LastQty}:{f.LastPx}"));
}
