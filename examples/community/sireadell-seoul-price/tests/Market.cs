using System.Globalization;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;

namespace Sireadell.SeoulPrice.Tests;

/// <summary>Made-up prices on both exchanges, and a run of the strategy over them in the real Engine.</summary>
internal static class Market
{
    public const long Hour = 3_600_000_000_000L;
    public const long Day = 24 * Hour;

    public static readonly Venue Binance = new("BINANCE");
    public static readonly Venue Upbit = new("UPBIT");
    public static readonly DateOnly First = new(2020, 11, 1);
    public static readonly string[] Codes = ["BTC", "XRP", "ETH", "BCH", "XLM", "ADA", "TRX"];

    public static MarketKey Perp(string code) => new(new Symbol(code + "USDT-PERP"), Binance);

    public static MarketKey Won(string code) => new(new Symbol("KRW-" + code), Upbit);

    /// <summary>Closes of both exchanges that wander together and apart.</summary>
    public static Closes[] Wander(int coins, int days, int seed)
    {
        Random random = new(seed);
        double[] price = [.. Enumerable.Range(1, coins + 1).Select(i => 10.0 * i)];
        Closes[] rows = new Closes[days];
        for (int day = 0; day < days; day++)
        {
            double[] won = new double[coins + 1];
            for (int i = 0; i <= coins; i++)
            {
                price[i] = Math.Round(price[i] * Math.Exp(0.06 * (random.NextDouble() - 0.5)), 4);
                won[i] = Math.Round(price[i] * 1100 * Math.Exp(0.02 * random.NextDouble()), 2);
            }

            rows[day] = new Closes(won, [.. price]);
        }

        return rows;
    }

    public static long Midnight(int day) => (First.AddDays(day + 1).DayNumber - DateOnly.FromDateTime(DateTime.UnixEpoch).DayNumber) * Day;

    /// <summary>The price between two closes, in three equal steps over the day.</summary>
    public static decimal Step(Closes[] rows, int coin, int day, int third)
    {
        double to = rows[day].Binance[coin];
        double from = day == 0 ? to : rows[day - 1].Binance[coin];
        return third == 3 ? (decimal)to : Math.Round((decimal)(from + ((to - from) * third / 3)), 4);
    }

    public static IEnumerable<IData> Data(Closes[] rows, decimal rate = 0m, int from = 0, Func<int, int, bool>? missing = null)
    {
        for (int day = from; day < rows.Length; day++)
        {
            for (int third = 1; third <= 3; third++)
            {
                long at = Midnight(day) - ((3 - third) * 8 * Hour);
                for (int i = 0; i < rows[0].Seoul.Length; i++)
                {
                    decimal open = Step(rows, i, day, third - 1);
                    decimal close = Step(rows, i, day, third);
                    yield return Candle(new CandleSeries(Perp(Codes[i]), new SamplingRule(8, SamplingMethod.Hour, PriceType.Last)), open, close, 4, at);
                    if (third == 3 && missing?.Invoke(i, day) != true)
                    {
                        decimal won = (decimal)rows[day].Seoul[i];
                        yield return Candle(new CandleSeries(Won(Codes[i]), new SamplingRule(1, SamplingMethod.Day, PriceType.Last)), won, won, 2, at);
                    }

                    if (rate != 0m)
                    {
                        yield return new FundingRateUpdate(Perp(Codes[i]), rate, null, new UnixNanos(at + (Hour / 3600)), new UnixNanos(at + (Hour / 3600)));
                    }
                }
            }
        }
    }

    public static BacktestEngine Engine(SeoulPriceStrategy strategy, IEnumerable<IData> data, int coins)
    {
        BacktestEngine engine = new(new BacktestEngineConfig());
        foreach (string code in Codes[..(coins + 1)])
        {
            engine.AddInstrument(new CryptoPerpetual(Spec(Perp(code), InstrumentClass.Swap, code, Currencies.USDT, 4, 3)));
            engine.AddInstrument(new CurrencyPair(Spec(Won(code), InstrumentClass.Spot, code, Currency.FromCode("KRW"), 2, 3)));
        }

        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Binance,
            AccountType = AccountType.Margin,
            DefaultLeverage = 3m,
            StartingBalances = [new Money(100_000m, Currencies.USDT)],
            FeeModel = new PercentFeeModel(0.0015m),
        });
        engine.AddVenue(new SimulatedVenueConfig { Venue = Upbit, AccountType = AccountType.Cash, StartingBalances = [new Money(1m, Currency.FromCode("KRW"))] });
        engine.AddData(data.OrderBy(d => d.EventTime.Value));
        engine.AddStrategy(strategy);
        return engine;
    }

    public static SeoulPriceStrategy Strategy(int coins, Mode mode = Mode.Rule) =>
        new(new SeoulPriceConfig { StrategyId = new StrategyId("SEOUL-T"), Coins = Codes[1..(coins + 1)], Mode = mode });

    public static BacktestResult Run(IEnumerable<IData> data, int coins, Mode mode = Mode.Rule)
    {
        using BacktestEngine engine = Engine(Strategy(coins, mode), data, coins);
        engine.Run();
        BacktestResult result = engine.GetResult();
        Assert.Empty(result.FaultedStrategies);
        return result;
    }

    public static string Print(BacktestResult result, long until = long.MaxValue) => string.Join('|', result.Fills
        .Where(f => f.EventTime.Value <= until)
        .Select(f => string.Create(CultureInfo.InvariantCulture, $"{f.EventTime.Value}:{f.MarketKey}:{f.Side}:{f.LastQty.Value}:{f.LastPx.Value}")));

    private static Bar Candle(CandleSeries series, decimal open, decimal close, int places, long at) => new(
        series,
        new Price(open, (byte)places),
        new Price(Math.Max(open, close), (byte)places),
        new Price(Math.Min(open, close), (byte)places),
        new Price(close, (byte)places),
        new Quantity(1_000_000_000m, 3),
        new UnixNanos(at),
        new UnixNanos(at));

    private static InstrumentSpec Spec(MarketKey id, InstrumentClass kind, string code, Currency quote, byte price, byte size) => new()
    {
        Id = id,
        RawSymbol = id.Symbol,
        AssetClass = AssetClass.Crypto,
        InstrumentClass = kind,
        BaseCurrency = Currency.FromCode(code),
        QuoteCurrency = quote,
        SettlementCurrency = quote,
        PricePrecision = price,
        SizePrecision = size,
        PriceIncrement = new Price(new decimal(1, 0, 0, false, price), price),
        SizeIncrement = new Quantity(new decimal(1, 0, 0, false, size), size),
        MarginInit = kind == InstrumentClass.Swap ? 0.05m : 1m,
        MarginMaint = kind == InstrumentClass.Swap ? 0.025m : 0m,
    };
}
