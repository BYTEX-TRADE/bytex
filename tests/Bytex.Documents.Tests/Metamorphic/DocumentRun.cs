using System.Globalization;
using System.Text.RegularExpressions;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;

namespace Bytex.Documents.Tests.Metamorphic;

internal sealed record Candle(decimal Open, decimal High, decimal Low, decimal Close, decimal Volume);

/// <summary>
/// One backtest of a document, written down so that it can be compared with another: every order, fill and decision
/// with its minute, in the units of the unscaled market.
/// </summary>
internal sealed partial class DocumentRun
{
    public const string Market = "bx-market:v2/SIM/BTCUSDT-PERP";
    public const int SlowStep = 5;
    private const decimal Deposit = 10_000m;
    private static readonly DateTimeOffset _start = new(2026, 3, 2, 0, 0, 0, TimeSpan.Zero);

    public List<(decimal Minute, string Text)> Orders { get; } = [];

    public List<(decimal Minute, string Text)> Fills { get; } = [];

    public List<(decimal Minute, string Text)> Decisions { get; } = [];

    /// <summary>The account's total against the total worked out from the fills and the funding alone.</summary>
    public (decimal Reported, decimal FromFills) Worth { get; private set; }

    public (decimal Reported, decimal FromFills) Position { get; private set; }

    public bool Faulted { get; private set; }

    /// <summary>Prices around 1,000 in steps of 0.02, a tenth of a candle's volume enough for some orders and not for others.</summary>
    public static List<Candle> Candles(int seed, int count)
    {
        static decimal OnTick(double price) => Math.Round((decimal)price * 50m) / 50m;

        Random random = new(seed);
        double spread = 0.0005 + (random.NextDouble() * 0.004);
        double price = 1_000;
        List<Candle> candles = [];
        for (int i = 0; i < count; i++)
        {
            double open = random.Next(8) == 0 ? price * (1 + ((random.NextDouble() - 0.5) * spread)) : price;
            double close = open * (1 + ((random.NextDouble() - 0.5) * 2 * spread));
            double high = Math.Max(open, close) * (1 + (random.NextDouble() * spread));
            double low = Math.Min(open, close) * (1 - (random.NextDouble() * spread));
            candles.Add(new(OnTick(open), OnTick(high), OnTick(low), OnTick(close), Math.Round((decimal)(5 + (random.NextDouble() * 60)), 2)));
            price = (double)OnTick(close);
        }

        return candles;
    }

    public static DocumentRun Of(StrategyDocument document, IReadOnlyList<Candle> candles, BarExecutionMode mode, decimal scale = 1m, int daysLater = 0)
    {
        Instrument instrument = Perpetual(scale);
        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "metamorphic" });
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = instrument.Venue,
            AccountType = AccountType.Margin,
            DefaultLeverage = 5m,
            StartingBalances = [new Money(Deposit, Currencies.USDT)],
            BarExecution = mode,
        });
        UnixNanos start = UnixNanos.FromDateTimeOffset(_start.AddDays(daysLater));
        engine.AddData(Data(instrument, candles, start, scale));
        DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = document, StrategyId = new StrategyId("Doc-001") });
        engine.AddStrategy(strategy);
        engine.Run();
        return new DocumentRun(engine.GetResult(), strategy, start, scale, candles[^1].Close * scale);
    }

    private DocumentRun(BacktestResult result, DocumentStrategy strategy, UnixNanos start, decimal scale, decimal lastPrice)
    {
        decimal Minute(UnixNanos time) => (time.Value - start.Value) / 60_000_000_000m;
        string Price(Price? price) => Number(price?.Value / scale);
        string Size(Quantity size) => Number(size.Value * scale);

        Faulted = result.FaultedStrategies.Count > 0;
        foreach (OrderReportRow o in result.Orders)
        {
            Orders.Add((Minute(o.CreatedTime), $"{o.Side} {o.Type} {Size(o.Quantity)} at {Price(o.Price)} trigger {Price(o.TriggerPrice)} {o.TimeInForce}: {o.Status}, filled {Size(o.FilledQuantity)}"));
        }

        decimal cash = Deposit + result.Funding.Sum(f => f.Amount);
        decimal held = 0m;
        foreach (FillReportRow f in result.Fills)
        {
            Fills.Add((Minute(f.EventTime), $"{f.Side} {Size(f.LastQty)} at {Price(f.LastPx)} {f.LiquiditySide}, fee {Number(f.Commission.Amount)}"));
            decimal signed = f.Side == OrderSide.Buy ? f.LastQty.Value : -f.LastQty.Value;
            cash -= (signed * f.LastPx.Value) + f.Commission.Amount;
            held += signed;
        }

        foreach (StrategyEvent d in strategy.Decisions)
        {
            string values = string.Join(", ", d.Values.OrderBy(v => v.Key, StringComparer.Ordinal).Select(v => $"{v.Key}={v.Value}"));
            Decisions.Add((Minute(d.EventTime), OrderIds().Replace($"{d.NodeId} {d.Kind}: {d.Message} {values}", "O-")));
        }

        List<PositionReportRow> open = [.. result.Positions.Where(p => p.TsClosed is null)];
        Position = (open.Sum(p => p.Side == PositionSide.Short ? -p.Quantity.Value : p.Quantity.Value), held);
        decimal balance = result.Accounts.Where(a => a.Currency == Currencies.USDT).Select(a => a.Total).LastOrDefault(Deposit);
        Worth = (balance + open.Sum(p => p.UnrealizedPnl?.Amount ?? 0m), cash + (held * lastPrice));
    }

    private static string Number(decimal? value) => value is { } v ? Math.Round(v, 9).ToString("0.#########", CultureInfo.InvariantCulture) : "none";

    // An order id carries the date and time it was made at.
    [GeneratedRegex(@"OL?-\d{8}-\d{6}-")]
    private static partial Regex OrderIds();

    private static CryptoPerpetual Perpetual(decimal scale) => new(new InstrumentSpec
    {
        Id = MarketKey.Parse(Market),
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Swap,
        QuoteCurrency = Currencies.USDT,
        SettlementCurrency = Currencies.USDT,
        BaseCurrency = Currencies.BTC,
        PricePrecision = 2,
        SizePrecision = 5,
        PriceIncrement = new Price(0.02m * scale, 2),
        SizeIncrement = new Quantity(0.001m / scale, 5),
        MinQuantity = new Quantity(0.001m / scale, 5),
        MakerFee = 0.0002m,
        TakerFee = 0.0005m,
        MarginInit = 0.1m,
        MarginMaint = 0.05m,
    });

    private static List<IData> Data(Instrument instrument, IReadOnlyList<Candle> candles, UnixNanos start, decimal scale)
    {
        UnixNanos At(decimal minute) => start.AddNanos((long)(minute * 60_000_000_000m));
        Bar Made(int step, IReadOnlyList<Candle> part, UnixNanos time) => new(
            new CandleSeries(instrument.Id, new SamplingRule(step, SamplingMethod.Minute, PriceType.Last)),
            instrument.MakePrice(part[0].Open * scale), instrument.MakePrice(part.Max(c => c.High) * scale), instrument.MakePrice(part.Min(c => c.Low) * scale),
            instrument.MakePrice(part[^1].Close * scale), instrument.MakeQuantity(part.Sum(c => c.Volume) / scale), time, time);

        List<IData> data = [];
        for (int i = 0; i < candles.Count; i++)
        {
            if (i % 60 == 30)
            {
                data.Add(new FundingRateUpdate(instrument.Id, i % 120 == 30 ? 0.0001m : -0.00005m, At(i + 60.5m), At(i + 0.5m), At(i + 0.5m)));
            }

            if (i % SlowStep == SlowStep - 1)
            {
                data.Add(Made(SlowStep, [.. candles.Skip(i + 1 - SlowStep).Take(SlowStep)], At(i + 1)));
            }

            data.Add(Made(1, [candles[i]], At(i + 1)));
        }

        return data;
    }
}
