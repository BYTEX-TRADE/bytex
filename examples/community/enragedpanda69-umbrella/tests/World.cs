using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;

namespace EnragedPanda69.Umbrella.Tests;

/// <summary>
/// A made-up market of one coin, or of several at the same price, that costs 1,000 unless a test says otherwise. A put is worth what it would pay today plus 20, two
/// less to a seller and two more to a buyer, so every answer can be worked out by hand. The real engine runs the real strategy on it.
/// </summary>
internal sealed class World
{
    public static readonly DateTimeOffset Start = new(2024, 1, 1, 0, 0, 0, TimeSpan.Zero);
    public static readonly MarketKey Coin = Okx.Spot("BTC"), Short = Okx.Perpetual("BTC");

    public int Months { get; init; } = 2;

    public UmbrellaConfig Config { get; init; } = new() { Coins = ["BTC"] };

    public Func<DateTimeOffset, decimal> Price { get; init; } = _ => 1000m;

    /// <summary>What a short is paid at a moment, as a share of its value.</summary>
    public Func<DateTimeOffset, decimal> Funding { get; init; } = _ => 0m;

    /// <summary>The strikes that can be bought on a roll day.</summary>
    public Func<DateTimeOffset, decimal[]> Strikes { get; init; } = _ => [800m, 900m, 1000m];

    /// <summary>What a put is worth beyond what it would pay today.</summary>
    public decimal Hope { get; init; } = 20m;

    /// <summary>How many puts can be bought or sold at a moment.</summary>
    public Func<DateTimeOffset, decimal> PutsOnOffer { get; init; } = _ => 1000m;

    /// <summary>How long before its roll day a put already has prices.</summary>
    public TimeSpan PutsKnownBefore { get; init; }

    public decimal Leverage { get; init; } = 10m;

    public bool ChargesOptionFees { get; init; } = true;

    /// <summary>A moment at which one of the markets has no price.</summary>
    public Func<MarketKey, DateTimeOffset, bool> Silent { get; init; } = (_, _) => false;

    public BacktestResult Run()
    {
        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "world", StopOnRuntimeModuleFault = true });
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Okx.Venue,
            AccountType = AccountType.Margin,
            StartingBalances = [new Money(100_000m, Currencies.USDT)],
            DefaultLeverage = Leverage,
            Modules = ChargesOptionFees ? [new OptionFees()] : [],
        });

        List<IData> data = [];
        DateTimeOffset end = Start.AddMonths(Months);
        foreach ((string coin, bool perpetual) in Config.Coins.SelectMany(c => new[] { (c, false), (c, true) }))
        {
            Instrument market = Okx.Market(coin, perpetual);
            engine.AddInstrument(market);
            for (DateTimeOffset time = Start; time <= end; time = time.AddHours(8))
            {
                data.Add(Quote(market, Price(time), Price(time), 1000m, time));
            }
        }

        for (DateTimeOffset listed = Start; listed < end; listed = listed.AddMonths(1))
        {
            foreach ((string coin, decimal strike) in Config.Coins.SelectMany(c => Strikes(listed).Select(s => (c, s))))
            {
                // Beside the put that is wanted there is one that ends a week earlier, which must be left alone.
                foreach (int early in new[] { 0, 7 })
                {
                    OptionContract put = Okx.Put(coin, Okx.Expiry(listed).AddDays(-early), strike, listed);
                    engine.AddInstrument(put);
                    for (DateTimeOffset time = listed - PutsKnownBefore; time <= listed.AddMonths(1); time = time.AddHours(8))
                    {
                        bool tradable = time <= listed || time == listed.AddMonths(1);
                        decimal worth = Math.Max(0m, strike - Price(time)) + Hope;
                        data.Add(Quote(put, worth - (tradable ? 2m : 0m), worth + (tradable ? 2m : 0m), tradable ? PutsOnOffer(time) : 0m, time));
                    }
                }
            }
        }

        for (DateTimeOffset time = Start; time <= end; time = time.AddHours(8))
        {
            data.Add(new FundingRateUpdate(Short, Funding(time), null, UnixNanos.FromDateTimeOffset(time), UnixNanos.FromDateTimeOffset(time)));
        }

        engine.AddData(data.Where(d => d is not QuoteTick || !Silent(d.MarketKey!.Value, d.EventTime.ToDateTimeOffset())));
        engine.AddStrategy(new Umbrella(Config with { StrategyId = new StrategyId("Umbrella-001") }));
        engine.Run();
        return engine.GetResult();
    }

    public static UnixNanos At(int month, int day = 1) => UnixNanos.FromDateTimeOffset(new DateTimeOffset(2024, month, day, 0, 0, 0, TimeSpan.Zero));

    /// <summary>What the account is worth at midnight.</summary>
    public static decimal Worth(BacktestResult result, int month, int day = 1) => result.EquityCurves[Currencies.USDT].Single(p => p.Timestamp == At(month, day)).Equity;

    /// <summary>What was bought less what was sold up to the end of a month's first day.</summary>
    public static decimal Held(BacktestResult result, int month, Func<MarketKey, bool> which) => result.Fills
        .Where(f => f.EventTime < At(month, 2) && which(f.MarketKey))
        .Sum(f => f.Side == OrderSide.Buy ? f.LastQty.Value : -f.LastQty.Value);

    public static bool IsPut(MarketKey market) => market.Symbol.Value.EndsWith("-P", StringComparison.Ordinal);

    private static QuoteTick Quote(Instrument market, decimal bid, decimal ask, decimal size, DateTimeOffset time)
    {
        UnixNanos now = UnixNanos.FromDateTimeOffset(time);
        return new QuoteTick(market.Id, market.MakePrice(bid), market.MakePrice(ask), market.MakeQuantity(size), market.MakeQuantity(size), now, now);
    }
}
