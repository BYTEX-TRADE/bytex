using Bytex.Core.Adapters;
using Bytex.Core.Engines;
using Bytex.Core.Messaging;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Model.Reports;
using Bytex.Core.Tests.Support;
using Bytex.Core.Trading;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bytex.Core.Tests.Engines;

public sealed class BatchOneRecovery
{
    private static readonly MarketKey Market = TestIds.BtcUsdt;
    private static readonly UnixNanos Now = TestOrders.T0;

    private static FillReport Trade(Order order, string id, string px, int second = 0) =>
        new(TestEvents.AccountFor(order), order.MarketKey, order.VenueOrderId ?? new VenueOrderId("recovered"), new TradeId(id),
            order.Side, Quantity.Parse("1"), Price.Parse(px), Money.Zero(Currencies.USDT), LiquiditySide.Taker,
            Now + TimeSpan.FromSeconds(second), Now, Guid.NewGuid(), order.ClientOrderId);

    private static OrderStatusReport Status(Order order) =>
        new(TestEvents.AccountFor(order), order.MarketKey, order.ClientOrderId, order.VenueOrderId ?? new VenueOrderId("recovered"),
            order.Side, order.Type, order.TimeInForce, OrderStatus.Filled, order.Quantity, order.Quantity, Now,
            Now + TimeSpan.FromSeconds(10), Now, Guid.NewGuid());

    private static ExecutionMassStatus Page(ExecHarness h, OrderStatusReport[] orders, FillReport[] fills, PositionStatusReport[]? positions = null) =>
        new(h.Client.ClientId, h.Client.AccountId, TestIds.Binance, orders, fills, positions ?? [], Now, Guid.NewGuid());

    [Fact]
    public void Issue4422_RecoverReleasedFromTradesOnly()
    {
        ExecHarness h = new();
        var o = TestOrders.Market("released", Market, OrderSide.Buy, "1");
        h.Cache.AddOrder(o);
        h.Engine.Process(new OrderReleased(o.ModuleHostId, o.StrategyId, Market, o.ClientOrderId, Price.Parse("101"), Guid.NewGuid(), Now, Now));
        var page = Page(h, [], [Trade(o, "one", "101")]);
        h.Engine.ReconcileMassStatus(page);
        h.Engine.ReconcileMassStatus(page);
        Assert.Equal(OrderStatus.Filled, o.Status);
        Assert.Single(o.Events.OfType<OrderSubmitted>());
        Assert.Single(o.Events.OfType<OrderFilled>());
        Assert.Equal(1m, Assert.Single(h.Cache.PositionsOpen()).SignedQuantity);
    }

    [Fact]
    public void Issue5908_FormerVenueLegStaysOnTheStrategy()
    {
        ExecHarness h = new();
        var o = h.SubmitAndAccept(TestOrders.Limit("changed", Market, OrderSide.Buy, "2", "110"));
        var old = Trade(o, "before", "99") with { ClientOrderId = null };
        VenueOrderId next = new("current");
        h.Engine.Process(TestEvents.Updated(o, "2") with { VenueOrderId = next });
        PositionStatusReport lot = new(h.Client.AccountId, Market, PositionSide.Long, Quantity.Parse("1"),
            Now, Now, Guid.NewGuid(), AvgPxOpen: 99m);
        var page = Page(h, [], [old], [lot]);
        h.Engine.ReconcileMassStatus(page);
        h.Engine.ReconcileMassStatus(page);
        Assert.Equal(1m, o.FilledQuantity.Value);
        Assert.Equal(next, o.VenueOrderId);
        Assert.Equal(o.StrategyId, Assert.Single(h.Cache.PositionsOpen()).StrategyId);
    }

    [Fact]
    public void Issue4436_UnresolvedRecoveryIsObservable()
    {
        ExecHarness h = new();
        MarketKey absent = new(new Symbol("GAP"), TestIds.Binance);
        var unknown = TestOrders.Market("missing", absent, OrderSide.Buy, "1");
        PositionStatusReport noPrice = new(h.Client.AccountId, Market, PositionSide.Long, Quantity.Parse("1"),
            Now, Now, Guid.NewGuid());
        h.Engine.ReconcileMassStatus(Page(h, [Status(unknown)], [], [noPrice]));
        Assert.Equal(2, h.Engine.ReconciliationFailures);
        Assert.Contains("price", h.Engine.LastReconciliationError, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(h.Cache.PositionsOpen());
    }

    [Fact]
    public void Issue5974_ReplayAcrossOrdersInVenueTime()
    {
        ExecHarness h = new();
        var buy = h.SubmitAndAccept(TestOrders.Market("purchases", Market, OrderSide.Buy, "2"));
        var sell = h.SubmitAndAccept(TestOrders.Market("sale", Market, OrderSide.Sell, "1"));
        var page = Page(h, [Status(buy), Status(sell)],
            [Trade(buy, "third", "130", 3), Trade(sell, "second", "120", 2), Trade(buy, "first", "100", 1)]);
        h.Engine.ReconcileMassStatus(page);
        h.Engine.ReconcileMassStatus(page);
        var lot = Assert.Single(h.Cache.PositionsOpen());
        Assert.Equal(1m, lot.SignedQuantity);
        Assert.Equal(130m, lot.AvgPxOpen);
        Assert.Equal(20m, Assert.Single(h.Cache.PositionsClosed()).RealizedPnl.Amount);
    }

    [Fact]
    public async Task Issue3474_QueryWaitsForRuntimeDispatch()
    {
        System.Collections.Concurrent.ConcurrentQueue<Action> loop = new();
        using var runtime = new Bytex.Core.TradingRuntime.TradingRuntime(new() { ModuleHostId = TestIds.ModuleHost },
            new Bytex.Core.Timing.TestClock(Now), post: loop.Enqueue);
        var client = new RecordingExecutionClient(runtime.Services, TestIds.Binance);
        runtime.AddExecutionClient(client);
        runtime.Cache.AddInstrument(TestInstruments.BtcUsdt());
        var o = TestOrders.Market("queried", Market, OrderSide.Buy, "1");
        runtime.Cache.AddOrder(o);
        client.EmitSubmitted(o);
        client.OrderReport = Status(o);
        client.Fills = [Trade(o, "match", "107")];
        var query = new QueryOrder(o.ModuleHostId, o.StrategyId, Market, o.ClientOrderId, null, null, Guid.NewGuid(), Now);
        await Task.Run(() => client.QueryOrderAsync(query, CancellationToken.None));
        Assert.Equal(OrderStatus.Submitted, o.Status);
        client.EmitFilled(o, "match", "1", "107");
        Assert.True(loop.TryDequeue(out var process));
        process();
        Assert.Single(o.Events.OfType<OrderFilled>());
        Assert.Equal(1m, Assert.Single(runtime.Cache.PositionsOpen()).SignedQuantity);
    }

    [Fact]
    public void Issue3499_StartupFaultStaysTerminal()
    {
        using TradingRuntimeHarness h = new();
        ProbeRuntimeModule module = new();
        module.StartAction = module.Fault;
        h.TradingRuntime.ModuleHost.AddRuntimeModule(module);
        module.Start();
        Assert.True(module.IsFaulted);
        Assert.False(module.IsRunning);
        Assert.Single(module.Calls, name => name == "OnFault");
    }

    [Fact]
    public void Issue4511_NeverStartedModuleKeepsCheckpoint()
    {
        using TradingRuntimeHarness h = new();
        h.TradingRuntime.Start();
        ProbeRuntimeModule module = new();
        h.TradingRuntime.ModuleHost.AddRuntimeModule(module);
        h.Cache.SaveRuntimeModuleState(module.RuntimeModuleId, new Dictionary<string, byte[]> { ["checkpoint"] = [42] });
        h.TradingRuntime.Stop();
        Assert.DoesNotContain("OnSave", module.Calls);
        Assert.Equal(42, h.Cache.LoadRuntimeModuleState(module.RuntimeModuleId)!["checkpoint"][0]);
        h.TradingRuntime.Start();
        module.StateToSave["checkpoint"] = [99];
        h.TradingRuntime.Stop();
        Assert.Equal(99, h.Cache.LoadRuntimeModuleState(module.RuntimeModuleId)!["checkpoint"][0]);
    }
}
