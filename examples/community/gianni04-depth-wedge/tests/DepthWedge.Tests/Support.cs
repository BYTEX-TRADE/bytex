using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace DepthWedge.Tests;

/// <summary>Synthetic world. Times are seconds after 2023-01-01 10:00:00 UTC.</summary>
internal static class W
{
    public static readonly MarketKey Id = new(new Symbol("BTC-USDT-SWAP"), new Venue("OKX"));
    public const long Second = 1_000_000_000L;
    public const long Base = 1_672_567_200L * Second;
    public const decimal Midnight = -36_000m;

    public static UnixNanos At(decimal s) => new(Base + (long)(s * Second));

    public static decimal Secs(UnixNanos t) => (t.Value - Base) / 1_000_000_000m;

    /// <summary>Seconds of an UTC time of day on 2023-01-01.</summary>
    public static decimal Clock(int h, int m, decimal s = 0m) => Midnight + h * 3600 + m * 60 + s;

    public static Price Px(decimal v) => new(v, 1);

    public static Quantity Qty(decimal v) => new(v, 4);

    public static CryptoPerpetual Perp() => new(new InstrumentSpec
    {
        Id = Id, AssetClass = AssetClass.Crypto, InstrumentClass = InstrumentClass.Swap,
        QuoteCurrency = Currencies.USDT, BaseCurrency = Currencies.BTC, SettlementCurrency = Currencies.USDT,
        PricePrecision = 1, SizePrecision = 4, PriceIncrement = Px(0.1m), SizeIncrement = Qty(0.0001m),
        MarginInit = 0.01m, MarginMaint = 0.004m, MakerFee = 0.0002m, TakerFee = 0.0005m,
    });

    public static OrderBookDepth Depth(UnixNanos t, IEnumerable<(decimal Price, decimal Size)> bids, IEnumerable<(decimal Price, decimal Size)> asks) =>
        new(Id, [.. bids.Select(l => new BookLevel(Px(l.Price), Qty(l.Size)))], [.. asks.Select(l => new BookLevel(Px(l.Price), Qty(l.Size)))],
            RecordFlags.Snapshot | RecordFlags.Last, 0, t, t);

    /// <summary>Levels 0.1 apart. Default touch 10000.0 / 10000.2, mid 10000.1.</summary>
    public static OrderBookDepth Book(decimal s, decimal bid = 10000.0m, decimal? ask = null, decimal size = 5m, int levels = 25,
        Func<int, decimal>? bidSize = null, Func<int, decimal>? askSize = null)
    {
        decimal a = ask ?? bid + 0.2m;
        return Depth(At(s), Enumerable.Range(0, levels).Select(i => (bid - 0.1m * i, bidSize?.Invoke(i) ?? size)),
            Enumerable.Range(0, levels).Select(i => (a + 0.1m * i, askSize?.Invoke(i) ?? size)));
    }

    /// <summary>A book quoting mid -0.1 / +0.1.</summary>
    public static OrderBookDepth Mid(decimal s, decimal mid, decimal size = 5m) => Book(s, mid - 0.1m, mid + 0.1m, size);

    public static TradeTick Print(decimal s, decimal price, decimal size, AggressorSide side = AggressorSide.Seller) =>
        new(Id, Px(price), Qty(size), side, new TradeId($"t{At(s).Value}-{price}-{size}-{(int)side}"), At(s), At(s));

    /// <summary>Flat books every <paramref name="step"/> seconds over [from, to].</summary>
    public static List<IData> Flat(decimal from, decimal to, decimal step = 30m, decimal bid = 10000.0m)
    {
        List<IData> list = [];
        for (decimal s = from; s <= to; s += step)
        {
            list.Add(Book(s, bid));
        }

        return list;
    }

    public static DepthWedgeConfig Config(Func<DepthWedgeConfig, DepthWedgeConfig>? change = null)
    {
        var config = new DepthWedgeConfig
        {
            StrategyId = new StrategyId("DepthWedge-001"), MarketKey = Id, QueueShield = false,
            LogEvents = false, LogCommands = false,
        };
        return change?.Invoke(config) ?? config;
    }
}

/// <summary>Strategy whose signal is a function of the book time in seconds.</summary>
internal sealed class Scripted(DepthWedgeConfig config, Func<decimal, int>? signal) : DepthWedgeStrategy(config)
{
    public List<string> Fills { get; } = [];

    public List<int> Signals { get; } = [];

    public Action<Scripted>? AfterBook { get; set; }

    public Exception? Failure { get; private set; }

    public IDictionary<string, byte[]> Snapshot() => OnSave();

    public void Restore(IDictionary<string, byte[]> state) => OnLoad(state);

    protected override int Signal(OrderBook book)
    {
        int s = signal is null ? base.Signal(book) : signal(W.Secs(book.TsLast));
        Signals.Add(s);
        return s;
    }

    protected override void OnOrderBook(OrderBook book)
    {
        base.OnOrderBook(book);
        try
        {
            AfterBook?.Invoke(this);
        }
        catch (Exception e)
        {
            Failure ??= e;
        }
    }

    protected override void OnOrderFilled(OrderFilled e)
    {
        base.OnOrderFilled(e);
        Fills.Add(FormattableString.Invariant($"{(e.IsBuy ? "B" : "S")} {e.LastQty.Value:0.####}@{e.LastPx.Value:0.0} {W.Secs(e.EventTime):0.#########}"));
    }
}

/// <summary>A real engine, configured like backtest.json.</summary>
internal sealed class Sim : IDisposable
{
    public BacktestEngine Engine { get; }

    public DepthWedgeConfig Config { get; }

    public Scripted S { get; private set; }

    private readonly Func<decimal, int>? _signal;
    private readonly List<string> _earlierFills = [];

    public Sim(DepthWedgeConfig config, Func<decimal, int>? signal, Action<Scripted>? afterBook = null)
    {
        Config = config;
        _signal = signal;
        Engine = new BacktestEngine(new BacktestEngineConfig { StopOnRuntimeModuleFault = true });
        Engine.AddInstrument(W.Perp());
        Engine.AddVenue(new BacktestVenueConfig
        {
            Venue = "OKX", AccountType = AccountType.Margin, OmsType = OmsType.Netting,
            StartingBalances = ["10000 USDT"], Latency = TimeSpan.FromSeconds(1), FillSizing = FillSizing.AvailableSize,
            BookType = BookType.L2, ProbFillOnLimit = 1m, Liquidate = true, DefaultLeverage = 1m,
        }.ToVenueConfig());
        S = new Scripted(config, signal) { AfterBook = afterBook };
        Engine.AddStrategy(S);
    }

    public static Sim Run(DepthWedgeConfig config, Func<decimal, int>? signal, IEnumerable<IData> data, Action<Scripted>? afterBook = null)
    {
        var sim = new Sim(config, signal, afterBook);
        sim.Engine.AddData(data);
        sim.Engine.Run();
        sim.Check();
        return sim;
    }

    public void Feed(IEnumerable<IData> data)
    {
        Engine.AddData(data);
        Engine.Run(streaming: true);
        Check();
    }

    /// <summary>Replaces the strategy by a fresh instance holding only the saved state.</summary>
    public IDictionary<string, byte[]> Restart()
    {
        IDictionary<string, byte[]> state = S.Snapshot();
        Action<Scripted>? after = S.AfterBook;
        _earlierFills.AddRange(S.Fills);
        S.Stop();
        Assert.True(Engine.ModuleHost.RemoveStrategy(Config.StrategyId!.Value));
        S = new Scripted(Config, _signal) { AfterBook = after };
        Engine.AddStrategy(S);
        S.Restore(state);
        S.Start();
        return state;
    }

    public List<string> Fills => [.. _earlierFills, .. S.Fills];

    public List<Order> Orders => [.. Engine.Cache.Orders().OrderBy(o => o.CreatedTime.Value)];

    public List<Order> Entries => [.. Orders.Where(o => !o.IsReduceOnly)];

    public List<Order> Exits => [.. Orders.Where(o => o.IsReduceOnly)];

    public decimal VenuePosition => Engine.Cache.PositionsOpen().Sum(p => p.SignedQuantity);

    public string Describe() => string.Join(" | ", Orders.Select(o => FormattableString.Invariant(
        $"{W.Secs(o.CreatedTime)} {o.Side} {o.Type} {o.Quantity.Value:0.####} {o.Price?.Value:0.0} {o.IsReduceOnly} {o.Status} {o.FilledQuantity.Value:0.####}")));

    /// <summary>Invariants that hold after every scenario.</summary>
    public void Check()
    {
        Assert.Null(S.Failure);
        Assert.NotEqual(ComponentState.Faulted, S.State);
        decimal position = 0m;
        foreach (string fill in Fills)
        {
            string[] parts = fill.Split(' ', '@');
            decimal before = position;
            position += (parts[0] == "B" ? 1m : -1m) * decimal.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture);
            Assert.False(before > 0m && position < 0m || before < 0m && position > 0m, "position flipped: " + string.Join(";", Fills));
        }

        Assert.Equal(position, S.NetPosition);
        Assert.Equal(position, VenuePosition);
        Assert.True(Math.Abs(position) <= 1.0m, "position doubled: " + position);
        Assert.True(Engine.Cache.OrdersOpen().Count(o => !o.IsReduceOnly) <= 1, "two working entries");
        foreach (Order order in Orders)
        {
            if (order.IsReduceOnly)
            {
                Assert.Equal(OrderType.Market, order.Type);
            }
            else
            {
                Assert.Equal(Config.EntryMode == "market" ? OrderType.Market : OrderType.Limit, order.Type);
            }

            if (!order.IsReduceOnly && order.Type == OrderType.Limit)
            {
                Assert.True(order.IsPostOnly);
                Assert.Equal(TimeInForce.Gtc, order.TimeInForce);
            }
        }
    }

    public void Dispose() => Engine.Dispose();
}
