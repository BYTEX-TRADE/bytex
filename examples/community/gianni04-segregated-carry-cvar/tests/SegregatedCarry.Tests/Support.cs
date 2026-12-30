global using Bytex.Backtest;
global using Bytex.Core.Model;
global using Bytex.Core.Model.Data;
global using Bytex.Core.Model.Identifiers;
global using Bytex.Core.Model.Instruments;
global using Bytex.Core.Model.Orders;
global using Bytex.Core.Model.Primitives;
global using SegregatedCarry;
global using Xunit;
using System.Globalization;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace SegregatedCarry.Tests;

/// <summary>A further asset: prices are the world's times Scale; SizePrecision 0 gives a whole-coin lot like SOL.</summary>
public sealed record Coin(string Name, decimal Scale = 1m, byte SizePrecision = 3)
{
    public Func<int, decimal>? Funding { get; init; }
    public Func<int, bool> MissingSpot { get; init; } = _ => false;
}

/// <summary>
/// A synthetic BTC world (plus optional further coins) on the segregated (BINANCESPOT + BINANCEPERP + BRIDGE) or unified (UNI) venues.
/// Bar k (1-based) is stamped Origin + k hours; open = previous close. Functions take k.
/// </summary>
public sealed class World
{
    public static readonly UnixNanos Origin = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2021, 1, 1, 0, 0, 0, TimeSpan.Zero));

    public int Hours { get; init; } = 30 * 24;
    public bool Unified { get; init; }

    /// <summary>Spot close; default a small zig-zag around 100.</summary>
    public Func<int, decimal> Spot { get; set; } = k => 100m + (0.05m * (k % 5));

    /// <summary>Perp close minus spot close.</summary>
    public Func<int, decimal> Basis { get; set; } = k => 0.02m * (k % 3);

    /// <summary>Rate settled every 8h, at bar k.</summary>
    public Func<int, decimal> Funding { get; set; } = _ => 0.001m;

    public Func<int, decimal?> SpotOpen { get; set; } = _ => null;
    public Func<int, decimal?> PerpHigh { get; set; } = _ => null;
    public Func<int, bool> MissingSpot { get; set; } = _ => false;
    public Func<int, bool> MissingPerp { get; set; } = _ => false;
    public Func<int, decimal?> PerpOpen { get; set; } = _ => null;

    /// <summary>Volume of spot bar k and of perp bar k; 0 is a bar without a trade.</summary>
    public Func<int, decimal> SpotVolume { get; set; } = _ => 1_000_000m;
    public Func<int, decimal> PerpVolume { get; set; } = _ => 1_000_000m;

    /// <summary>Hours between settlements; Funding(k) is the rate of the settlement at bar k.</summary>
    public int FundingHours { get; init; } = 8;

    /// <summary>Truncates the data (not the configured flatten) after this bar.</summary>
    public int? DataUntil { get; init; }

    public IReadOnlyList<Coin> More { get; init; } = [];

    private IEnumerable<Coin> Coins() => new[] { new Coin("BTC") { Funding = Funding, MissingSpot = MissingSpot } }.Concat(More);

    public MarketKey SpotOf(string coin) => new(new Symbol(coin + "USDT"), new Venue(Unified ? "UNI" : "BINANCESPOT"));

    public MarketKey PerpOf(string coin) => new(new Symbol(coin + (Unified ? "USDT-PERP" : "USDT")), new Venue(Unified ? "UNI" : "BINANCEPERP"));

    public static UnixNanos At(int k) => Origin.Add(TimeSpan.FromHours(k));

    public static string Iso(int k) => At(k).ToDateTimeOffset().UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    public MarketKey SpotKey => SpotOf("BTC");

    public MarketKey PerpKey => PerpOf("BTC");

    public SegregatedCarryConfig Config(string channel) => new()
    {
        Assets = Coins().Select(c => new AssetConfig { Name = c.Name, Spot = SpotOf(c.Name), Perp = PerpOf(c.Name), Signal = SpotOf(c.Name) }).ToList(),
        Channel = channel,
        Unified = Unified,
        MinHistoryDays = 5,
        FlattenAt = Iso(Hours - 3),
    };

    public Instrument[] Instruments() => Coins().SelectMany(c => new Instrument[]
    {
        new CurrencyPair(Spec(c, SpotOf(c.Name), InstrumentClass.Spot, Unified ? 1m : 0m, 0m, Unified ? 0.0012m : 0.001m)),
        new CryptoPerpetual(Spec(c, PerpOf(c.Name), InstrumentClass.Swap, 0.01m, 0.004m, Unified ? 0.0007m : 0.0005m)),
    }).ToArray();

    private static InstrumentSpec Spec(Coin coin, MarketKey id, InstrumentClass kind, decimal marginInit, decimal marginMaint, decimal taker)
    {
        var step = new Quantity(coin.SizePrecision == 0 ? 1m : 0.001m, coin.SizePrecision);
        return new InstrumentSpec
        {
            Id = id, AssetClass = AssetClass.Crypto, InstrumentClass = kind, QuoteCurrency = Currencies.USDT,
            BaseCurrency = coin.Name == "ETH" ? Currencies.ETH : coin.Name == "SOL" ? Currencies.SOL : Currencies.BTC,
            SettlementCurrency = Currencies.USDT, PricePrecision = 2, SizePrecision = coin.SizePrecision,
            PriceIncrement = new Price(0.01m, 2), SizeIncrement = step, MinQuantity = step,
            MinNotional = new Money(kind == InstrumentClass.Spot ? 5m : 50m, Currencies.USDT),
            MarginInit = marginInit, MarginMaint = marginMaint, MakerFee = taker, TakerFee = taker,
        };
    }

    public static CandleSeries Series(MarketKey id) => new(id, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last));

    public List<IData> Data()
    {
        var data = new List<IData>();
        int last = DataUntil ?? Hours;
        for (int k = 1; k <= last; k++)
        {
            foreach (Coin c in Coins())
            {
                decimal s0 = Spot(Math.Max(1, k - 1)), now = Spot(k);
                if (!c.MissingSpot(k))
                {
                    data.Add(Bar(SpotOf(c.Name), k, (SpotOpen(k) ?? s0) * c.Scale, now * c.Scale, null, SpotVolume(k)));
                }

                if (!MissingPerp(k))
                {
                    data.Add(Bar(PerpOf(c.Name), k, (PerpOpen(k) ?? (s0 + Basis(Math.Max(1, k - 1)))) * c.Scale, (now + Basis(k)) * c.Scale, PerpHigh(k) * c.Scale, PerpVolume(k)));
                }
            }
        }

        for (int k = FundingHours; k <= last; k += FundingHours) // bars BEFORE funding
        {
            foreach (Coin c in Coins())
            {
                decimal rate = (c.Funding ?? Funding)(k);
                data.Add(new FundingRateUpdate(PerpOf(c.Name), rate, null, At(k), At(k)));
                data.Add(new FundingRateUpdate(SpotOf(c.Name), rate, null, At(k), At(k)));
            }
        }

        return data;
    }

    private static Bar Bar(MarketKey id, int k, decimal open, decimal close, decimal? high, decimal volume)
    {
        static Price Px(decimal p) => new(decimal.Round(p, 2), 2);
        return new Bar(Series(id), Px(open), Px(Math.Max(high ?? 0m, Math.Max(open, close) + 0.01m)), Px(Math.Min(open, close) - 0.01m), Px(close),
            new Quantity(volume, 3), At(k), At(k));
    }

    public BacktestVenueConfig[] Venues(SegregatedCarryConfig config)
    {
        SimulationModuleConfig[] modules = [new() { Name = "transfer", Parameters = new Dictionary<string, string> { ["channel"] = config.Channel } }];
        BacktestVenueConfig Venue(string name, AccountType type, decimal usdt, decimal? fee) => new()
        {
            Venue = name,
            AccountType = type,
            OmsType = OmsType.Netting,
            StartingBalances = [usdt.ToString(CultureInfo.InvariantCulture) + " USDT"],
            Latency = TimeSpan.FromSeconds(1),
            DefaultLeverage = type == AccountType.Margin ? 20m : 1m,
            Liquidate = true,
            BarVolumeShare = null,
            Fees = fee is { } f ? new FeeSettings { Mode = "custom", Maker = f, Taker = f } : null,
            Modules = type == AccountType.Margin || name != "UNI" ? modules : [],
        };

        if (Unified)
        {
            return [Venue("UNI", AccountType.Margin, 100_000m, null)];
        }

        return
        [
            Venue("BINANCESPOT", AccountType.Cash, 100_000m * config.Alpha, config.SpotTakerFee),
            Venue("BINANCEPERP", AccountType.Margin, 100_000m * (1m - config.Alpha), config.PerpTakerFee),
            Venue("BRIDGE", AccountType.Cash, 0m, null),
        ];
    }

    private static int _runs;

    public BacktestEngine Engine(SegregatedCarryConfig config)
    {
        var engine = new BacktestEngine();
        foreach (BacktestVenueConfig venue in Venues(config))
        {
            engine.AddVenue(venue.ToVenueConfig([new SegregatedCarryPlugin()]));
        }

        foreach (Instrument instrument in Instruments())
        {
            engine.AddInstrument(instrument);
        }

        return engine;
    }

    public Outcome Run(Func<SegregatedCarryConfig, SegregatedCarryConfig>? change = null, int? restartFrom = null)
    {
        SegregatedCarryConfig config = Config("test-" + Interlocked.Increment(ref _runs).ToString(CultureInfo.InvariantCulture));
        config = change?.Invoke(config) ?? config;
        using BacktestEngine engine = Engine(config);

        var strategy = new SegregatedCarryStrategy(config) { RestartFrom = restartFrom is { } r ? At(r) : null };
        engine.AddStrategy(strategy);
        engine.AddData(Data());
        engine.Run();
        BacktestResult result = engine.GetResult();
        decimal Residual(MarketKey key) => engine.Cache.PositionsOpen(marketKey: key).Sum(p => p.SignedQuantity);
        return new Outcome(result, strategy.Events.ToList(), strategy.RiskRows.ToList(),
            config.Assets.Sum(a => Math.Abs(Residual(a.Spot))), config.Assets.Sum(a => Math.Abs(Residual(a.Perp))));
    }
}

public sealed record Outcome(BacktestResult Result, List<string> Events, List<string> Rows, decimal SpotResidual, decimal PerpResidual)
{
    public IEnumerable<string> Of(string type) => Events.Where(e => e.Split(',')[1] == type);

    public decimal EndEquity => Result.EquityCurves[Currencies.USDT][^1].Equity;

    /// <summary>No fault, no denied or rejected order, flat at the end, and the strategy's equity equals the engine's at every log row.</summary>
    public void AssertClean()
    {
        Assert.Empty(Result.FaultedStrategies);
        Assert.Empty(Of("denied"));
        Assert.Empty(Of("rejected"));
        Assert.DoesNotContain(Result.Orders, o => o.Status is OrderStatus.Denied or OrderStatus.Rejected);
        Assert.Equal(0m, SpotResidual);
        Assert.Equal(0m, PerpResidual);
        var curve = Result.EquityCurves[Currencies.USDT].ToDictionary(p => p.Timestamp.Value, p => p.Equity);
        Assert.NotEmpty(Rows);
        foreach (string[] row in Rows.Select(r => r.Split(',')))
        {
            long t = UnixNanos.FromDateTimeOffset(DateTimeOffset.Parse(row[0], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal)).Value;
            Assert.True(Math.Abs(decimal.Parse(row[1], CultureInfo.InvariantCulture) - curve[t]) < 0.000001m, $"{curve[t]} vs {string.Join(',', row)}");
        }
    }
}
