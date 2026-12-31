using System.Text.Json;
using Bytex.Backtest;
using Bytex.Core.Caching;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Portfolios;
using Bytex.Core.Timing;
using Bytex.Core.Trading;
using Bytex.Documents.Annotations;
using Bytex.Documents.Catalog;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bytex.Documents.Tests;

// Run the catalog evaluator directly so the test controls individual closes, delayed execution
// events and restart boundaries. Use the actual runtime cache, instrument and order factory.
internal sealed class NodeHarness : IStrategyServices, IDisposable
{
    private readonly BacktestEngine _engine = new(new BacktestEngineConfig { RunId = "node" });
    private readonly StrategyDocument _document = Fixtures.Example("ema-cross");

    public NodeHarness(Instrument? instrument = null)
    {
        Market = instrument ?? Fixtures.BtcUsdt();
        _engine.AddInstrument(Market);
        OrderFactory = new OrderFactory(new ModuleHostId("Host-001"), StrategyId, Clock);
    }

    public Instrument Market { get; }
    public IClock Clock => _engine.TradingRuntime.Clock;
    public Cache Store => _engine.TradingRuntime.Cache;
    public ICache Cache => Store;
    public IPortfolio Portfolio => _engine.TradingRuntime.Portfolio;
    public ILogger Log => NullLogger.Instance;
    public StrategyId StrategyId { get; } = new("Doc-001");
    public OrderFactory OrderFactory { get; }
    public TradingEnvironment Environment => TradingEnvironment.Backtest;
    public IReadOnlyList<Annotation> Annotations { get; set; } = [];
    public List<Order> Orders { get; } = [];
    public List<Order> Canceled { get; } = [];
    public List<(Order Order, Quantity? Quantity, Price? Price, Price? Trigger)> Modified { get; } = [];
    public List<decimal> Signals { get; } = [];
    public int CloseRequests { get; private set; }

    public void SubmitOrder(Order order)
    {
        // A single-leg host routes a reduction to its sole open position.
        PositionId? leg = order.IsReduceOnly && Cache.PositionsOpen(marketKey: order.MarketKey, strategyId: order.StrategyId) is [var position]
            ? position.Id : null;
        Store.AddOrder(order, leg);
        Orders.Add(order);
        OnSubmit?.Invoke(order);
    }

    public void SubmitOrderList(OrderList list)
    {
        foreach (Order order in list.Orders)
        {
            SubmitOrder(order);
        }
    }

    public void ModifyOrder(Order order, Quantity? quantity = null, Price? price = null, Price? triggerPrice = null)
        => Modified.Add((order, quantity, price, triggerPrice));
    public void CancelOrder(Order order) => Canceled.Add(order);
    public void CancelAllOrders(MarketKey marketKey) => throw new InvalidOperationException();
    public void CloseAllPositions(MarketKey marketKey)
    {
        CloseRequests++;
        OnClose?.Invoke();
    }
    public void PublishSignal(string name, decimal value) => Signals.Add(value);
    internal List<(string Kind, string Message)> Decisions { get; } = [];
    public void Emit(string nodeId, string kind, string message, IReadOnlyDictionary<string, string>? values = null) =>
        Decisions.Add((kind, message));
    public void RequestStop(string reason) => throw new InvalidOperationException();
    public void Dispose() => _engine.Dispose();

    public INodeEvaluator Create(string type, object? settings = null, string[]? inputs = null, bool cachedOnly = false, NodeCatalog? catalog = null)
    {
        NodeTypeDescriptor descriptor = (catalog ?? NodeCatalog.Default).Find(type)!;
        NodeDef def = new() { Id = "probe", Type = type, Params = JsonSerializer.SerializeToElement(settings) };
        return descriptor.Factory!(new NodeBuildContext(_document, def, descriptor,
            new NodeParams(def.Params, new Dictionary<string, decimal>()), cachedOnly ? null : Market, Market.Id,
            Fixtures.MinuteBars(Market), (inputs ?? []).ToHashSet(StringComparer.Ordinal), this));
    }

    public INodeEvaluator Restart(INodeEvaluator node, string type, object? settings = null, string[]? inputs = null)
    {
        JsonElement state = Assert.IsAssignableFrom<IStatefulNode>(node).SaveState();
        INodeEvaluator fresh = Create(type, settings, inputs);
        Assert.IsAssignableFrom<IStatefulNode>(fresh).LoadState(state);
        return fresh;
    }

    public Bar Candle(int minute, decimal close, decimal volume = 1m, decimal? open = null)
    {
        UnixNanos time = UnixNanos.FromSeconds(60L * minute);
        decimal start = open ?? close;
        return new Bar(Fixtures.MinuteBars(Market), Market.MakePrice(start), Market.MakePrice(Math.Max(start, close)),
            Market.MakePrice(Math.Min(start, close)), Market.MakePrice(close), Market.MakeQuantity(volume), time, time);
    }

    public IReadOnlyDictionary<string, object?> Eval(INodeEvaluator node, int index,
        Dictionary<string, object?>? values = null, Bar? bar = null, QuoteTick? quote = null, TradeTick? trade = null, bool warm = false)
    {
        Frame frame = new();
        // These are populated by the runtime in production and expose no public setters.
        void Set(string key, object? value) => typeof(Frame).GetProperty(key)!.SetValue(frame, value);
        if (warm)
        {
            typeof(Frame).GetProperty("IsWarmup", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)?.SetValue(frame, true);
        }
        Set(nameof(Frame.Index), (long)index);
        Set(nameof(Frame.Bar), bar ?? Candle(index, 100m));
        Set(nameof(Frame.Quote), quote);
        Set(nameof(Frame.Trade), trade);
        Set(nameof(Frame.Trigger), quote is not null ? FrameTrigger.Quote : trade is not null ? FrameTrigger.Trade : FrameTrigger.BarClose);
        Dictionary<string, string> wires = new();
        foreach ((string port, object? value) in values ?? [])
        {
            wires[port] = "input:" + port;
            frame.Set("input:" + port, value);
        }

        node.Evaluate(new EvalContext(frame, "probe", wires, this));
        return frame.Values.Where(p => p.Key.StartsWith("probe:", StringComparison.Ordinal))
            .ToDictionary(p => p.Key[6..], p => p.Value, StringComparer.Ordinal);
    }

    private int _trade;
    public Action<Order>? OnSubmit { get; set; }
    public Action? OnClose { get; set; }

    public OrderFilled Fill(decimal change, decimal price, PositionId pid, int minute = 1, Order? order = null, StrategyId? owner = null)
    {
        int n = ++_trade;
        UnixNanos time = UnixNanos.FromSeconds(60L * minute);
        return new OrderFilled(OrderFactory.ModuleHostId, owner ?? StrategyId, Market.Id,
            order?.ClientOrderId ?? new ClientOrderId($"entry{n}"), new VenueOrderId($"venue{n}"), new AccountId("SIM-001"),
            new TradeId($"trade{n}"), pid, change > 0m ? OrderSide.Buy : OrderSide.Sell, order?.Type ?? OrderType.Market,
            Market.MakeQuantity(Math.Abs(change)), Market.MakePrice(price), Market.QuoteCurrency,
            Money.Zero(Market.SettlementCurrency), LiquiditySide.Taker, Guid.NewGuid(), time, time);
    }

    public Position Open(decimal size, decimal price, INodeEvaluator? observer = null, StrategyId? owner = null, int minute = 0)
    {
        Position p = new(Market, Fill(size, price, new PositionId($"pos{_trade}"), minute, owner: owner));
        Store.AddPosition(p);
        (observer as IPositionEventObserver)?.OnPositionEvent(new PositionOpened(p.ModuleHostId, p.StrategyId, Market.Id,
            p.Id, p.AccountId, p.OpeningOrderId, p.EntrySide, p.Side, p.Quantity, p.Quantity, p.PeakQuantity, p.LastQty,
            p.LastPx, p.SettlementCurrency, p.AvgPxOpen, p.RealizedPnl, Money.Zero(p.SettlementCurrency),
            p.TsOpened, Guid.NewGuid(), p.TsLast, p.TsLast));
        return p;
    }

    public void Change(Position p, decimal change, decimal price, INodeEvaluator? observer = null, int minute = 1)
    {
        p.Apply(Fill(change, price, p.Id, minute, owner: p.StrategyId));
        Store.UpdatePosition(p);
        PositionEvent e = p.IsClosed
            ? new PositionClosed(p.ModuleHostId, p.StrategyId, Market.Id, p.Id, p.AccountId, p.OpeningOrderId, p.ClosingOrderId,
                p.EntrySide, p.PeakQuantity, p.LastQty, p.LastPx, p.SettlementCurrency, p.AvgPxOpen, p.AvgPxClose,
                p.RealizedPnl, p.TsOpened, p.TsClosed, p.Duration, Guid.NewGuid(), p.TsLast, p.TsLast)
            : new PositionChanged(p.ModuleHostId, p.StrategyId, Market.Id, p.Id, p.AccountId, p.OpeningOrderId, p.EntrySide,
                p.Side, p.Quantity, p.Quantity, p.PeakQuantity, p.LastQty, p.LastPx, p.SettlementCurrency, p.AvgPxOpen,
                p.AvgPxClose, p.RealizedPnl, Money.Zero(p.SettlementCurrency), p.TsOpened, Guid.NewGuid(), p.TsLast, p.TsLast);
        (observer as IPositionEventObserver)?.OnPositionEvent(e);
    }

    public void Execute(INodeEvaluator node, Order order, decimal size, decimal price)
    {
        var fill = Fill(order.IsBuy ? size : -size, price, new PositionId("filled"), order: order);
        order.Apply(fill);
        Store.UpdateOrder(order);
        ((IOrderEventObserver)node).OnOrderEvent(fill);
    }

    public void Cancel(INodeEvaluator node, Order order)
    {
        var e = new OrderCanceled(OrderFactory.ModuleHostId, StrategyId, Market.Id, order.ClientOrderId, null, null, Guid.NewGuid(), default, default);
        order.Apply(e);
        Store.UpdateOrder(order);
        ((IOrderEventObserver)node).OnOrderEvent(e);
    }

    public PositionClosed CloseEvent(decimal pnl = -1m) => new(OrderFactory.ModuleHostId, StrategyId, Market.Id,
        new PositionId("P1"), null, new ClientOrderId("entry"), new ClientOrderId("exit"), PositionSide.Long,
        Market.MakeQuantity(1), Market.MakeQuantity(1), Market.MakePrice(99m), Currencies.USDT, 100m, 99m,
        new Money(pnl, Currencies.USDT), default, default, null, Guid.NewGuid(), default, default);
}
