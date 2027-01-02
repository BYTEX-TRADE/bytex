using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;

namespace Sireadell.FiveHundredManagers.Tests;

/// <summary>Made-up markets, and a run of the strategy over them in the real Engine.</summary>
internal static class Market
{
    public const long Day = 86_400_000_000_000L;

    public static readonly Venue Venue = new("BINANCE");

    public static readonly DateOnly First = new(2020, 1, 1);

    public static readonly string[] Codes = ["BTC", "ETH", "BNB", "XRP", "LTC", "TRX", "LINK", "ADA", "ETC", "VET", "XLM", "NEO"];

    public static MarketKey Key(string code) => new(new Symbol(code + "USDT"), Venue);

    public static CurrencyPair Pair(string code) => new(new InstrumentSpec
    {
        Id = Key(code),
        RawSymbol = new Symbol(code + "USDT"),
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Spot,
        BaseCurrency = Currency.FromCode(code),
        QuoteCurrency = Currencies.USDT,
        PricePrecision = 6,
        SizePrecision = 4,
        PriceIncrement = new Price(0.000001m, 6),
        SizeIncrement = new Quantity(0.0001m, 4),
    });

    /// <summary>A history from closes, one row per coin. Each day opens where the last one closed.</summary>
    public static History Of(params double[][] closes)
    {
        History history = new(closes.Length);
        for (int day = 0; day < closes[0].Length; day++)
        {
            history.Add(First.AddDays(day), [.. closes.Select(c => Make(day == 0 ? c[0] : c[day - 1], c[day]))]);
        }

        return history;
    }

    public static Candle Make(double open, double close, double volume = 1e9) => new(open, Math.Max(open, close), Math.Min(open, close), close, volume);

    /// <summary>Candles of coins that wander together and apart. Row per day, then coin.</summary>
    public static Candle[][] Wander(int coins, int days, int seed)
    {
        Random random = new(seed);
        double[] price = [.. Enumerable.Range(1, coins).Select(i => 10.0 * i)];
        Candle[][] rows = new Candle[days][];
        for (int day = 0; day < days; day++)
        {
            double shared = random.NextDouble() - 0.5;
            rows[day] = new Candle[coins];
            for (int i = 0; i < coins; i++)
            {
                double open = price[i];
                double close = Math.Round(open * Math.Exp((0.06 * shared) + (0.06 * (random.NextDouble() - 0.5))), 6);
                double high = Math.Round(Math.Max(open, close) * (1 + (0.02 * random.NextDouble())), 6);
                double low = Math.Round(Math.Min(open, close) * (1 - (0.02 * random.NextDouble())), 6);
                rows[day][i] = new Candle(open, high, low, close, 1e9 * (0.5 + random.NextDouble()));
                price[i] = close;
            }
        }

        return rows;
    }

    public static History ToHistory(Candle[][] rows)
    {
        History history = new(rows[0].Length);
        for (int day = 0; day < rows.Length; day++)
        {
            history.Add(First.AddDays(day), rows[day]);
        }

        return history;
    }

    public static Bar ToBar(string code, int day, Candle c) => new(
        new CandleSeries(Key(code), new SamplingRule(1, SamplingMethod.Day, PriceType.Last)),
        new Price((decimal)c.Open, 6),
        new Price((decimal)c.High, 6),
        new Price((decimal)c.Low, 6),
        new Price((decimal)c.Close, 6),
        new Quantity(Math.Round((decimal)(c.Volume / c.Close), 4), 4),
        Stamp(day),
        Stamp(day));

    /// <summary>A day's candle is stamped with the moment the day ends.</summary>
    public static UnixNanos Stamp(int day) => new((First.AddDays(day + 1).DayNumber - DateOnly.FromDateTime(DateTime.UnixEpoch).DayNumber) * Day);

    public static BacktestEngine Engine(FiveHundredManagersStrategy strategy, Candle[][] rows, int from = 0, Money[]? balances = null)
    {
        BacktestEngine engine = new(new BacktestEngineConfig());
        string[] codes = Codes[..rows[0].Length];
        foreach (string code in codes)
        {
            engine.AddInstrument(Pair(code));
        }

        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Venue,
            AccountType = AccountType.Cash,
            StartingBalances = balances ?? [new Money(100_000m, Currencies.USDT)],
            FeeModel = new PercentFeeModel(0.0015m),
        });
        engine.AddData(Enumerable.Range(from, rows.Length - from).SelectMany(day => codes.Select((code, i) => (IData)ToBar(code, day, rows[day][i]))));
        engine.AddStrategy(strategy);
        return engine;
    }

    public static FiveHundredManagersStrategy Strategy(int coins, Mode mode, string from) =>
        new(new FiveHundredManagersConfig { StrategyId = new StrategyId("FiveHundredManagers-T"), Coins = Codes[..coins], Mode = mode, TradeFrom = from });

    public static BacktestResult Run(Candle[][] rows, Mode mode = Mode.Rule, string from = "2020-01-01")
    {
        using BacktestEngine engine = Engine(Strategy(rows[0].Length, mode, from), rows);
        engine.Run();
        BacktestResult result = engine.GetResult();
        Assert.Empty(result.FaultedStrategies);
        return result;
    }

    public static string Print(BacktestResult result) => string.Join('|', result.Fills
        .Select(f => FormattableString.Invariant($"{f.EventTime.Value}:{f.MarketKey}:{f.Side}:{f.LastQty.Value}:{f.LastPx.Value}")));
}
