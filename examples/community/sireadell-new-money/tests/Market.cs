using System.Globalization;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;

namespace Sireadell.NewMoney.Tests;

/// <summary>Made-up prices and counts of open contracts, and a run of the strategy over them in the real Engine.</summary>
internal static class Market
{
    public const long Hour = 3_600_000_000_000L;
    public const long Day = 24 * Hour;

    public static readonly Venue Binance = new("BINANCE");
    public static readonly Venue Contracts = new("CONTRACTS");
    public static readonly DateOnly First = new(2021, 12, 1);
    public static readonly string[] Codes = ["BTC", "ETH", "SOL", "XRP"];

    public static MarketKey Perp(string code) => new(new Symbol(code + "USDT-PERP"), Binance);

    public static MarketKey Open(string code) => new(new Symbol(code + "-OPEN"), Contracts);

    /// <summary>One day of every coin: its close, and the coins in open contracts.</summary>
    public sealed record Row(double[] Close, double[] Open);

    public static Row[] Wander(int days, int seed)
    {
        Random random = new(seed);
        double[] price = [.. Codes.Select((_, i) => 10.0 * (i + 1))];
        double[] open = [.. Codes.Select((_, i) => 1_000_000.0 * (i + 1))];
        Row[] rows = new Row[days];
        for (int day = 0; day < days; day++)
        {
            for (int i = 0; i < Codes.Length; i++)
            {
                price[i] = Math.Round(price[i] * Math.Exp(0.06 * (random.NextDouble() - 0.5)), 4);
                open[i] = Math.Round(open[i] * Math.Exp(0.1 * (random.NextDouble() - 0.5)));
            }

            rows[day] = new Row([.. price], [.. open]);
        }

        return rows;
    }

    public static bool IsSunday(int day) => First.AddDays(day).DayOfWeek == DayOfWeek.Sunday;

    public static long Midnight(int day) => (First.AddDays(day + 1).DayNumber - DateOnly.FromDateTime(DateTime.UnixEpoch).DayNumber) * Day;

    /// <summary>The price between two closes, in three equal steps over the day.</summary>
    public static decimal Step(Row[] rows, int coin, int day, int third)
    {
        double to = rows[day].Close[coin];
        double from = day == 0 ? to : rows[day - 1].Close[coin];
        return third == 3 ? (decimal)to : Math.Round((decimal)(from + ((to - from) * third / 3)), 4);
    }

    public static IEnumerable<IData> Data(Row[] rows, decimal rate = 0m, int from = 0, Func<int, int, bool>? missing = null)
    {
        for (int day = from; day < rows.Length; day++)
        {
            for (int third = 1; third <= 3; third++)
            {
                long at = Midnight(day) - ((3 - third) * 8 * Hour);
                for (int i = 0; i < Codes.Length; i++)
                {
                    decimal open = Step(rows, i, day, third - 1);
                    decimal close = Step(rows, i, day, third);
                    yield return Candle(new CandleSeries(Perp(Codes[i]), new SamplingRule(8, SamplingMethod.Hour, PriceType.Last)), open, close, 4, at);
                    if (third == 3 && IsSunday(day) && missing?.Invoke(i, day) != true)
                    {
                        decimal count = (decimal)rows[day].Open[i];
                        yield return Candle(new CandleSeries(Open(Codes[i]), new SamplingRule(1, SamplingMethod.Day, PriceType.Last)), count, count, 0, at);
                    }

                    if (rate != 0m)
                    {
                        yield return new FundingRateUpdate(Perp(Codes[i]), rate, null, new UnixNanos(at + (Hour / 3600)), new UnixNanos(at + (Hour / 3600)));
                    }
                }
            }
        }
    }

    public static BacktestEngine Engine(NewMoneyStrategy strategy, IEnumerable<IData> data)
    {
        BacktestEngine engine = new(new BacktestEngineConfig());
        foreach (string code in Codes)
        {
            engine.AddInstrument(new CryptoPerpetual(Spec(Perp(code), InstrumentClass.Swap, code, Currencies.USDT, 4, 3)));
            engine.AddInstrument(new CurrencyPair(Spec(Open(code), InstrumentClass.Spot, code, Currencies.USDT, 0, 3)));
        }

        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Binance,
            AccountType = AccountType.Margin,
            DefaultLeverage = 3m,
            StartingBalances = [new Bytex.Core.Model.Primitives.Money(100_000m, Currencies.USDT)],
            FeeModel = new PercentFeeModel(0.0015m),
        });
        engine.AddVenue(new SimulatedVenueConfig { Venue = Contracts, AccountType = AccountType.Cash, StartingBalances = [new Bytex.Core.Model.Primitives.Money(1m, Currencies.USDT)] });
        engine.AddData(data.OrderBy(d => d.EventTime.Value));
        engine.AddStrategy(strategy);
        return engine;
    }

    public static NewMoneyStrategy Strategy(Mode mode = Mode.Rule) =>
        new(new NewMoneyConfig { StrategyId = new StrategyId("MONEY-T"), Coins = Codes, Mode = mode });

    public static BacktestResult Run(IEnumerable<IData> data, Mode mode = Mode.Rule)
    {
        using BacktestEngine engine = Engine(Strategy(mode), data);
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
