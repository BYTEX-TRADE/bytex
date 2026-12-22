using Bytex.Backtest;
using Bytex.Core.Engines;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.TradingRuntime;

namespace ListingFade.Tests;

/// <summary>
/// A scripted venue: the hedge contract prints from hour 0, listings from the hour each one is added, and the real
/// strategy trades them in the real engine. Candles are flat unless a test bends them, so every fill is at a known price.
/// </summary>
internal sealed class Market
{
    public const string Hedge = "BTCUSDT-PERP";
    public const decimal HedgePrice = 50_000m;
    public const decimal Fee = 0.0005m;

    public static readonly UnixNanos Start = UnixNanos.Parse("2025-01-01T00:00:00Z");

    private readonly SortedDictionary<string, Instrument> _instruments = new(StringComparer.Ordinal);
    private readonly List<Bar> _bars = [];
    private readonly List<FundingRateUpdate> _funding = [];
    private readonly int _hours;

    public Market(int days)
    {
        _hours = days * 24;
        Add(Hedge, 0, HedgePrice, pricePrecision: 1, sizePrecision: 3);
    }

    public ListingFadeConfig Config { get; init; } = new() { HedgeMarketKey = Key(Hedge) };

    public static MarketKey Key(string symbol) => new(new Symbol(symbol), new Venue("BINANCE"));

    public static UnixNanos Hour(int hour) => Start + TimeSpan.FromHours(hour);

    /// <summary>Lists a contract: its first candle opens at <paramref name="fromHour"/>.</summary>
    /// <param name="bend">Changes the flat candle that closes at a given hour, or removes it by returning null.</param>
    public Market Add(string symbol, int fromHour, decimal price, Func<int, (decimal Open, decimal High, decimal Low, decimal Close)?>? bend = null, byte pricePrecision = 4, byte sizePrecision = 0, decimal volume = 10_000_000m)
    {
        Quantity lot = new(new decimal(1, 0, 0, false, sizePrecision), sizePrecision);
        CryptoPerpetual instrument = new(new InstrumentSpec
        {
            Id = Key(symbol),
            AssetClass = AssetClass.Crypto,
            InstrumentClass = InstrumentClass.Swap,
            BaseCurrency = Currency.FromCode(symbol[..3]),
            QuoteCurrency = Currencies.USDT,
            SettlementCurrency = Currencies.USDT,
            PricePrecision = pricePrecision,
            SizePrecision = sizePrecision,
            PriceIncrement = new Price(new decimal(1, 0, 0, false, pricePrecision), pricePrecision),
            SizeIncrement = lot,
            MinQuantity = lot,
            MarginInit = 1m,
            MarginMaint = 0.05m,
        });
        _instruments.Add(symbol, instrument);
        CandleSeries series = new(instrument.Id, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last));
        for (int hour = fromHour + 1; hour <= _hours; hour++)
        {
            if ((bend is null ? (price, price, price, price) : bend(hour)) is { } c)
            {
                _bars.Add(new Bar(series, instrument.MakePrice(c.Item1), instrument.MakePrice(c.Item2), instrument.MakePrice(c.Item3), instrument.MakePrice(c.Item4), instrument.MakeQuantity(volume), Hour(hour), Hour(hour)));
            }
        }

        return this;
    }

    public Market Funding(string symbol, int hour, decimal rate)
    {
        _funding.Add(new FundingRateUpdate(Key(symbol), rate, null, Hour(hour), Hour(hour)));
        return this;
    }

    /// <summary>Runs the strategy with funding ahead of candles and the hedge ahead of listings, as the shipped configuration does.</summary>
    public BacktestResult Run()
    {
        using BacktestEngine engine = new(new BacktestEngineConfig
        {
            RunId = "test",
            TradingRuntime = new TradingRuntimeConfig { Environment = TradingEnvironment.Backtest, LoadState = false, SaveState = false },
        });
        foreach (Instrument instrument in _instruments.Values)
        {
            engine.AddInstrument(instrument);
        }

        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = new Venue("BINANCE"),
            AccountType = AccountType.Margin,
            StartingBalances = [new Money(100_000m, Currencies.USDT)],
            FeeModel = FeeModel.From(new FeeSettings { Mode = FeeSettings.CustomMode, Maker = 0.0002m, Taker = Fee }),
        });
        engine.AddStrategy(new ListingFadeStrategy(Config with { StrategyId = new StrategyId("ListingFade-001") }));
        engine.AddData(_funding.Cast<IData>().Concat(_bars.Cast<IData>()));
        engine.Run();
        return engine.GetResult();
    }
}
