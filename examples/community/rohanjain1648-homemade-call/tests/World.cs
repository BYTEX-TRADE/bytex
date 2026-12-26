using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;

namespace HomemadeCalls.Tests;

/// <summary>
/// A market made of hourly closes. The price swings between 100 and 125 for a day, which makes the squared moves add
/// up to exactly 12 x (0.0625 + 0.04) = 1.23, and stands at 100 on Monday 8 January 2024 at 00:00 UTC, when the first
/// ticket is struck. With a budget of 246 its slope is 2 x 246 / (100 x 100 x 1.23) = 0.04 coins per USDT.
/// </summary>
internal static class World
{
    public const decimal Budget = 246m;

    public static readonly DateTimeOffset Monday = new(2024, 1, 8, 0, 0, 0, TimeSpan.Zero);

    private static readonly MarketKey Btc = new(new Symbol("BTCUSDT"), new Venue("BINANCE"));

    private static readonly CandleSeries Hourly = new(Btc, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last));

    /// <summary>A step of 0.1 days' moves is the square root of 0.01 x 100 x 100 x 1.23, or 11.09 USDT.</summary>
    public static HomemadeCallConfig Config(int days = 1) => new()
    {
        StrategyId = new StrategyId("HomemadeCall-001"),
        MarketKey = Btc,
        CandleSeries = Hourly,
        Days = days,
        Budget = Budget * days,
        MostValue = 1_000m,
        Step = 0.1m,
        SmallestOrder = 1m,
    };

    /// <summary>Runs the swinging days that size a ticket, then the closes given, the first of them at 01:00 on Monday.</summary>
    public static BacktestResult Run(HomemadeCallConfig config, IEnumerable<(decimal Close, decimal Volume)> after, FeeModel? fees = null,
        TimeSpan latency = default)
    {
        int before = (config.Days * 24) + 1;
        List<(decimal Close, decimal Volume)> closes = [];
        for (int i = before; i >= 0; i--)
        {
            closes.Add((i % 2 == 0 ? 100m : 125m, 1_000m));
        }

        closes.AddRange(after);
        CurrencyPair btc = new(new InstrumentSpec
        {
            Id = Btc,
            AssetClass = AssetClass.Crypto,
            InstrumentClass = InstrumentClass.Spot,
            QuoteCurrency = Currencies.USDT,
            BaseCurrency = Currencies.BTC,
            PricePrecision = 2,
            SizePrecision = 5,
            PriceIncrement = new Price(0.01m, 2),
            SizeIncrement = new Quantity(0.00001m, 5),
        });

        List<IData> bars = [];
        decimal open = closes[0].Close;
        UnixNanos time = UnixNanos.FromDateTimeOffset(Monday - TimeSpan.FromHours(before));
        foreach ((decimal close, decimal volume) in closes)
        {
            bars.Add(new Bar(Hourly, btc.MakePrice(open), btc.MakePrice(Math.Max(open, close)), btc.MakePrice(Math.Min(open, close)),
                btc.MakePrice(close), btc.MakeQuantity(volume), time, time));
            open = close;
            time += TimeSpan.FromHours(1);
        }

        using BacktestEngine engine = new(new BacktestEngineConfig());
        engine.AddInstrument(btc);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Btc.Venue,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(100_000m, Currencies.USDT)],
            FeeModel = fees ?? new PercentFeeModel(0m),
            LatencyModel = latency == default ? null : LatencyModel.Uniform(latency),
        });
        engine.AddData(bars);
        engine.AddStrategy(new HomemadeCall(config));
        engine.Run();
        return engine.GetResult();
    }

    public static BacktestResult Run(HomemadeCallConfig config, params decimal[] after) => Run(config, after.Select(close => (close, 1_000m)));

    /// <summary>Every fill as "Buy 0.8 @ 120", in order.</summary>
    public static string[] Tape(this BacktestResult result) =>
        [.. result.Fills.Select(f => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{f.Side} {f.LastQty.Value:0.#####} @ {f.LastPx.Value:0.##}"))];
}
