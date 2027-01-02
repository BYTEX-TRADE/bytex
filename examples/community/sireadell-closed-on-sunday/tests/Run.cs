using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;
using Sireadell.ClosedOnSunday.Tool;

namespace Sireadell.ClosedOnSunday.Tests;

/// <summary>Candles written by hand or made up, run through the Engine and read back as the tool reads a saved run.</summary>
internal static class Run
{
    // Hours counted from Monday 00:00 UTC of the first week.
    public const int Friday = 117;      // Friday 21:00, the end of the candle whose close is Friday's price
    public const int Look = 164;        // Sunday 20:00, the end of the candle whose close is compared
    public const int Sunday = 165;      // Sunday 21:00, the first moment to buy
    public const int Monday = 177;      // Monday 09:00 of the second week, the second moment

    public static long At(int hour) => Sample.Start + hour;

    /// <summary>A market that stands still at a price until the hour named, and then stands at the next one.</summary>
    public static List<HourCandle> Road(int hours, decimal start, params (int Hour, decimal Price)[] steps)
    {
        List<HourCandle> candles = [];
        decimal price = start;
        for (int hour = 0; hour < hours; hour++)
        {
            price = steps.Where(s => s.Hour == hour).Select(s => (decimal?)s.Price).SingleOrDefault() ?? price;
            candles.Add(Sample.Candle(At(hour), price, price));
        }

        return candles;
    }

    /// <summary>Made-up weeks, and the Monday after the last one until 20:00, so that every week is whole.</summary>
    public static List<HourCandle> Data(int weeks, int seed) => Sample.Data(weeks + 1, seed)[..((weeks * 168) + 20)];

    /// <summary>The same candles without those that begin in some hours, as in a maintenance of the exchange.</summary>
    public static List<HourCandle> Without(this List<HourCandle> candles, int from, int to) =>
        [.. candles.Where(c => c.Start < At(from) || c.Start >= At(to))];

    public static List<HourCandle> Volume(this List<HourCandle> candles, int from, int to, decimal volume) =>
        [.. candles.Select(c => c.Start >= At(from) && c.Start < At(to) ? c with { Volume = volume } : c)];

    public static ClosedOnSundayConfig Config(int markets, string id = "T-1") => new()
    {
        StrategyId = new StrategyId(id),
        Markets = Tool.Markets.Main[..markets],
        Amounts = [.. Enumerable.Repeat(100m, markets)],
    };

    public static BacktestEngine Engine(List<HourCandle>[] candles, ClosedOnSundayStrategy strategy, decimal fee = 0.001m)
    {
        BacktestEngine engine = new(new BacktestEngineConfig());
        List<IData> data = [];
        for (int i = 0; i < candles.Length; i++)
        {
            var pair = Sample.Pair(Tool.Markets.Main[i]);
            engine.AddInstrument(pair);
            data.AddRange(candles[i].Select(c => (IData)Tool.Markets.ToBar(pair, c)));
        }

        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Tool.Markets.Venue,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(100_000m, Currencies.USDT), new Money(100_000m, Currencies.TRY), new Money(100_000m, Currencies.BRL)],
            FeeModel = new PercentFeeModel(fee),
        });
        engine.AddData(data.OrderBy(d => d.EventTime.Value));
        engine.AddStrategy(strategy);
        return engine;
    }

    public static (Arm Arm, BacktestResult Result) InEngine(List<HourCandle>[] candles, ClosedOnSundayConfig? config = null, decimal fee = 0.001m)
    {
        config ??= Config(candles.Length);
        using BacktestEngine engine = Engine(candles, new ClosedOnSundayStrategy(config), fee);
        engine.Run();
        BacktestResult result = engine.GetResult();
        Assert.Empty(result.FaultedStrategies);
        return (Saved(config, result), result);
    }

    public static Arm Saved(ClosedOnSundayConfig config, params BacktestResult[] results)
    {
        List<SavedOrder> orders = [];
        foreach (BacktestResult result in results)
        {
            var sent = result.Orders.ToDictionary(o => o.ClientOrderId, o => o.CreatedTime.Value);
            orders.AddRange(result.Fills.Select(f => new SavedOrder(f.MarketKey.Symbol.Value, sent[f.ClientOrderId], f.EventTime.Value / Tool.Markets.Hour, f.LastPx.Value, f.LastQty.Value)));
        }

        return new Arm("T-1", config.Pick switch { Pick.Sunday => "sunday", Pick.Monday => "monday", _ => "rule" }, config.ShiftDays, config.DelayHours, [.. config.Markets], [.. config.Amounts], config.MinShare, orders);
    }

    public static Dictionary<string, Tape> Tapes(List<HourCandle>[] candles) => candles
        .Select((c, i) => (Symbol: Tool.Markets.Main[i], Candles: c))
        .ToDictionary(m => m.Symbol, m => new Tape(m.Symbol, m.Candles.Select(c => Tool.Markets.ToBar(Sample.Pair(m.Symbol), c)), 0.01m), StringComparer.Ordinal);

    /// <summary>The fills as hours after the start, with price and coins.</summary>
    public static (long Sent, long End, decimal Price, decimal Coins)[] Hours(this Arm arm, string market = "EURUSDT") =>
        [.. arm.Orders.Where(o => o.Market == market).Select(o => ((o.Sent / Tool.Markets.Hour) - Sample.Start, o.End - Sample.Start, o.Price, o.Coins))];
}
