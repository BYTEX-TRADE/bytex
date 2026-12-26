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
using Microsoft.Extensions.Logging;

namespace Bytex.Documents.Tests.Metamorphic;

internal sealed record Candle(decimal Open, decimal High, decimal Low, decimal Close, decimal Volume);

/// <summary>
/// One backtest of a document, written down so that it can be compared with another: every order, fill and decision
/// with its minute, in the units of the unscaled market.
/// </summary>
internal sealed partial class DocumentRun
{
    public const string OtherMarket = "bx-market:v2/SIM/ETHUSDT-PERP";
    private const string Perpetual = "bx-market:v2/SIM/BTCUSDT-PERP";
    private const string Coin = "bx-market:v2/CASH/BTCUSDT";
    private const string CashVenue = "CASH";

    // Little enough that some orders ask for more than there is.
    private const decimal Cash = 1_000m;
    private const decimal Coins = 1m;
    public const int SlowStep = 5;
    private const decimal Deposit = 10_000m;
    private static readonly DateTimeOffset _start = new(2026, 3, 2, 0, 0, 0, TimeSpan.Zero);

    public List<(decimal Minute, string Text)> Orders { get; } = [];

    public List<(decimal Minute, string Text)> Fills { get; } = [];

    public List<(decimal Minute, string Text)> Decisions { get; } = [];

    public static string Market(World world) => world.Spot ? Coin : Perpetual;

    /// <summary>What does not add up between the account, the positions, the orders and the fills, or null.</summary>
    public string? AccountError { get; }

    /// <summary>How many candles the strategy says it has seen, when that is not how many had closed while it ran.</summary>
    public string? CountError { get; }

    /// <summary>Why the strategy faulted, or null.</summary>
    public string? Fault { get; }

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

    // "others" holds the candles of a second market, which the document may or may not read.
    public static DocumentRun Of(
        StrategyDocument document, World world, IReadOnlyList<Candle> candles, IReadOnlyList<Candle>? others, BarExecutionMode mode, decimal scale = 1m, int daysLater = 0)
    {
        Instrument instrument = world.Spot ? new CurrencyPair(Spec(Coin, Currencies.BTC, scale)) : new CryptoPerpetual(Spec(Perpetual, Currencies.BTC, scale));
        Instrument other = new CryptoPerpetual(Spec(OtherMarket, Currencies.ETH, scale));
        FirstError log = new();
        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "metamorphic" }, log);
        engine.AddInstrument(instrument);
        engine.AddVenue(Venue(instrument.Venue, world, mode, scale));
        UnixNanos start = UnixNanos.FromDateTimeOffset(_start.AddDays(daysLater));
        if (others is not null)
        {
            engine.AddInstrument(other);
            if (other.Venue != instrument.Venue)
            {
                engine.AddVenue(Venue(other.Venue, world with { Spot = false }, mode, scale));
            }

            engine.AddData(Bars(other, others, start, scale));
        }

        engine.AddData(Bars(instrument, candles, start, scale));
        if (!world.Spot)
        {
            engine.AddData(Funding(instrument, candles.Count, start));
        }

        if (world.Ticks)
        {
            engine.AddData(Ticks(instrument, candles, start, scale));
        }

        DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = document, StrategyId = new StrategyId("Doc-001") });
        engine.AddStrategy(strategy);
        engine.Run();
        return new DocumentRun(engine.GetResult(), strategy, log, world, start, candles.Count, scale);
    }

    private DocumentRun(BacktestResult result, DocumentStrategy strategy, FirstError log, World world, UnixNanos start, int minutes, decimal scale)
    {
        decimal Minute(UnixNanos time) => (time.Value - start.Value) / 60_000_000_000m;
        string Price(Price? price) => Number(price?.Value / scale);
        string Size(Quantity size) => Number(size.Value * scale);

        Fault = result.FaultedStrategies.Count > 0 ? log.Text ?? "no reason was logged" : null;
        foreach (OrderReportRow o in result.Orders)
        {
            Orders.Add((Minute(o.CreatedTime), $"{o.MarketKey.Symbol} {o.Side} {o.Type} {Size(o.Quantity)} at {Price(o.Price)} trigger {Price(o.TriggerPrice)} {o.TimeInForce}: {o.Status}, filled {Size(o.FilledQuantity)}"));
        }

        foreach (FillReportRow f in result.Fills)
        {
            Fills.Add((Minute(f.EventTime), $"{f.MarketKey.Symbol} {f.Side} {Size(f.LastQty)} at {Price(f.LastPx)} {f.LiquiditySide}, fee {Number(f.Commission.Amount)}"));
        }

        foreach (StrategyEvent d in strategy.Decisions)
        {
            string values = string.Join(", ", d.Values.OrderBy(v => v.Key, StringComparer.Ordinal).Select(v => $"{v.Key}={v.Value}"));
            Decisions.Add((Minute(d.EventTime), OrderIds().Replace($"{d.NodeId} {d.Kind}: {d.Message} {values}", "O-")));
        }

        // It says goodbye when it stops, on its own or with the data.
        decimal end = Decisions.Where(d => d.Text.Contains("lifecycle: stopped", StringComparison.Ordinal)).Select(d => d.Minute).Append(minutes).First();
        CountError = Fault is null && strategy.BarIndex != (long)end ? $"{(long)end} candles had closed and the strategy counted {strategy.BarIndex}" : null;
        AccountError = Account(result, world, At(start, minutes), scale);
    }

    /// <summary>The account worked out again from the fills and the funding alone.</summary>
    private static string? Account(BacktestResult result, World world, UnixNanos last, decimal scale)
    {
        decimal allowed = 0.000001m * (1 + result.Fills.Count);
        decimal profit = result.Funding.Sum(f => f.Amount) - result.Fills.Sum(f => Signed(f) * f.LastPx.Value) - result.Fills.Sum(f => f.Commission.Amount);
        List<PositionReportRow> open = [.. result.Positions.Where(p => p.TsClosed is null)];
        foreach (IGrouping<MarketKey, FillReportRow> market in result.Fills.GroupBy(f => f.MarketKey))
        {
            decimal reported = open.Where(p => p.MarketKey == market.Key).Sum(p => p.Side == PositionSide.Short ? -p.Quantity.Value : p.Quantity.Value);
            if (reported != market.Sum(Signed))
            {
                return $"the position in {market.Key.Symbol} is {reported} and the fills make it {market.Sum(Signed)}";
            }
        }

        // Every order knows how much of it was filled.
        ILookup<ClientOrderId, FillReportRow> fills = result.Fills.ToLookup(f => f.ClientOrderId);
        if (result.Orders.FirstOrDefault(o => o.FilledQuantity.Value != fills[o.ClientOrderId].Sum(f => f.LastQty.Value) || o.FilledQuantity.Value > o.Quantity.Value) is { } wrong)
        {
            return $"an order for {wrong.Quantity} says {wrong.FilledQuantity} was filled and has fills for {fills[wrong.ClientOrderId].Sum(f => f.LastQty.Value)}";
        }

        // An order sent in pieces is sent whole once its time is up, which here is never more than a quarter of an hour.
        foreach (IGrouping<string, OrderReportRow> pieces in result.Orders.Where(o => PieceOf(o) is not null).GroupBy(o => PieceOf(o)!))
        {
            OrderReportRow whole = result.Orders.Single(o => o.ClientOrderId.Value == pieces.Key);
            decimal sent = pieces.Sum(o => o.Quantity.Value);
            bool over = (last.Value - whole.CreatedTime.Value) / 60_000_000_000m > 15;
            if (sent > whole.Quantity.Value || (over && whole.Status != OrderStatus.Canceled && sent != whole.Quantity.Value))
            {
                return $"an order for {whole.Quantity} was sent in pieces that make {sent}";
            }
        }

        List<AccountReportRow> balances = [.. result.Accounts.GroupBy(a => (a.AccountId, a.Currency)).Select(g => g.Last())];
        if (balances.Find(a => world.Spot && a.Total < 0) is { } below)
        {
            return $"the cash account holds {below.Total} {below.Currency}";
        }

        // Money and coins of a cash account are counted apart. A margin account holds what its open positions have cost until they close.
        decimal money = balances.Where(a => a.Currency == Currencies.USDT).Sum(a => a.Total - (a.AccountId.Value.StartsWith(CashVenue, StringComparison.Ordinal) ? Cash : Deposit));
        decimal held = open.Where(p => !world.Spot || p.MarketKey.Venue.Value != CashVenue).Sum(p => (p.Side == PositionSide.Short ? -p.Quantity.Value : p.Quantity.Value) * p.AvgPxOpen);
        if (balances.Count > 0 && Math.Abs(money - profit - held) > allowed)
        {
            return $"the account made {money} and the fills and the funding make it {profit + held}";
        }

        decimal coins = Coins / scale;
        decimal bought = result.Fills.Where(f => f.MarketKey.Venue.Value == CashVenue).Sum(Signed);
        return balances.Find(a => a.Currency == Currencies.BTC) is { } coin && Math.Abs(coin.Total - coins - bought) > allowed
            ? $"the account holds {coin.Total} BTC and the fills make it {coins + bought}"
            : null;
    }

    /// <summary>Keeps the first exception that the engine logs.</summary>
    private sealed class FirstError : ILoggerFactory, ILogger
    {
        public string? Text { get; private set; }

        public ILogger CreateLogger(string categoryName) => this;

        public void AddProvider(ILoggerProvider provider)
        {
        }

        public void Dispose()
        {
        }

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Error;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Text ??= exception?.ToString();
    }

    private static string? PieceOf(OrderReportRow order) =>
        order.ClientOrderId.Value.IndexOf("-E", StringComparison.Ordinal) is > 0 and int at ? order.ClientOrderId.Value[..at] : null;

    private static decimal Signed(FillReportRow fill) => fill.Side == OrderSide.Buy ? fill.LastQty.Value : -fill.LastQty.Value;

    private static SimulatedVenueConfig Venue(Venue venue, World world, BarExecutionMode mode, decimal scale) => new()
    {
        Venue = venue,
        AccountType = world.Spot ? AccountType.Cash : AccountType.Margin,
        DefaultLeverage = world.Spot ? 1m : 5m,
        StartingBalances = world.Spot ? [new Money(Cash, Currencies.USDT), new Money(Coins / scale, Currencies.BTC)] : [new Money(Deposit, Currencies.USDT)],
        BarExecution = mode,
        LatencyModel = LatencyModel.Uniform(TimeSpan.FromSeconds((double)world.Delay)),
    };

    private static string Number(decimal? value) => value is { } v ? Math.Round(v, 9).ToString("0.#########", CultureInfo.InvariantCulture) : "none";

    // An order id carries the date and time it was made at.
    [GeneratedRegex(@"OL?-\d{8}-\d{6}-")]
    private static partial Regex OrderIds();

    private static InstrumentSpec Spec(string market, Currency coin, decimal scale) => new()
    {
        Id = MarketKey.Parse(market),
        AssetClass = AssetClass.Crypto,
        InstrumentClass = market == Coin ? InstrumentClass.Spot : InstrumentClass.Swap,
        QuoteCurrency = Currencies.USDT,
        SettlementCurrency = Currencies.USDT,
        BaseCurrency = coin,
        PricePrecision = 4,
        SizePrecision = 5,
        PriceIncrement = new Price(0.02m * scale, 4),
        SizeIncrement = new Quantity(0.001m / scale, 5),
        MinQuantity = new Quantity(0.001m / scale, 5),
        MakerFee = 0.0002m,
        TakerFee = 0.0005m,
        MarginInit = 0.1m,
        MarginMaint = 0.05m,
    };

    private static UnixNanos At(UnixNanos start, decimal minute) => start.AddNanos((long)(minute * 60_000_000_000m));

    private static List<IData> Bars(Instrument instrument, IReadOnlyList<Candle> candles, UnixNanos start, decimal scale)
    {
        Bar Made(int step, IReadOnlyList<Candle> part, UnixNanos time) => new(
            new CandleSeries(instrument.Id, new SamplingRule(step, SamplingMethod.Minute, PriceType.Last)),
            instrument.MakePrice(part[0].Open * scale), instrument.MakePrice(part.Max(c => c.High) * scale), instrument.MakePrice(part.Min(c => c.Low) * scale),
            instrument.MakePrice(part[^1].Close * scale), instrument.MakeQuantity(part.Sum(c => c.Volume) / scale), time, time);

        List<IData> data = [];
        for (int i = 0; i < candles.Count; i++)
        {
            if (i % SlowStep == SlowStep - 1)
            {
                data.Add(Made(SlowStep, [.. candles.Skip(i + 1 - SlowStep).Take(SlowStep)], At(start, i + 1)));
            }

            data.Add(Made(1, [candles[i]], At(start, i + 1)));
        }

        return data;
    }

    private static List<IData> Funding(Instrument instrument, int minutes, UnixNanos start) =>
    [
        .. Enumerable.Range(0, minutes).Where(i => i % 60 == 30).Select(i =>
            new FundingRateUpdate(instrument.Id, i % 120 == 30 ? 0.0001m : -0.00005m, At(start, i + 60.5m), At(start, i + 0.5m), At(start, i + 0.5m))),
    ];

    /// <summary>The way through each candle in three trades, each just after a quote of one step either side of it.</summary>
    private static List<IData> Ticks(Instrument instrument, IReadOnlyList<Candle> candles, UnixNanos start, decimal scale)
    {
        List<IData> data = [];
        for (int i = 0; i < candles.Count; i++)
        {
            Candle c = candles[i];
            decimal[] path = c.High - c.Open < c.Open - c.Low ? [c.High, c.Low, c.Close] : [c.Low, c.High, c.Close];
            for (int k = 0; k < path.Length; k++)
            {
                UnixNanos quoted = At(start, i + ((k + 1) * 0.25m) - 0.05m);
                UnixNanos traded = At(start, i + ((k + 1) * 0.25m));
                Quantity size = instrument.MakeQuantity(Math.Round(c.Volume / 10m, 3) / scale);
                data.Add(new QuoteTick(instrument.Id, instrument.MakePrice((path[k] - 0.02m) * scale), instrument.MakePrice((path[k] + 0.02m) * scale), size, size, quoted, quoted));
                data.Add(new TradeTick(instrument.Id, instrument.MakePrice(path[k] * scale), size, k == 1 ? AggressorSide.Seller : AggressorSide.Buyer, new TradeId($"T{(i * 3) + k}"), traded, traded));
            }
        }

        return data;
    }
}
