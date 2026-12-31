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

public sealed class BatchOneTriggers
{
    private static readonly MarketKey Market = TestIds.BtcUsdt;
    private static readonly UnixNanos Now = TestOrders.T0;

    private static Order Hold(ExecHarness h, TriggerType type = TriggerType.LastPrice, TimeInForce tif = TimeInForce.Gtc)
    {
        OrderParams p = TestOrders.Params("armed", Market, OrderSide.Buy, "1.000", timeInForce: tif) with { EmulationTrigger = type };
        var order = StopMarketOrder.Create(p, Price.Parse("105.00"));
        h.Submit(order);
        Assert.True(order.IsEmulated);
        return order;
    }

    private static void BarAt(ExecHarness h, PriceType basis, string high, string close)
    {
        CandleSeries series = new(Market, new SamplingRule(1, SamplingMethod.Minute, basis));
        h.Clock.SetTime(h.Clock.Timestamp + TimeSpan.FromMinutes(1));
        Bar bar = new(series, Price.Parse("100.00"), Price.Parse(high), Price.Parse("99"), Price.Parse(close),
            Quantity.Parse("7"), h.Clock.Timestamp, h.Clock.Timestamp);
        h.Cache.AddBar(bar);
        h.Bus.Publish(Topics.Bars(series), bar);
    }

    [Fact]
    public void Issue3652_LastBarCrossesAndRetraces()
    {
        ExecHarness h = new();
        Hold(h);
        BarAt(h, PriceType.Last, "104", "103");
        Assert.Empty(h.Client.Commands);
        BarAt(h, PriceType.Last, "106", "103");
        Assert.Single(h.Client.Commands);
        BarAt(h, PriceType.Last, "107", "106");
        Assert.Single(h.Client.Commands);
        Assert.Equal(Price.Parse("106"), Assert.Single(h.OrderEvents.Messages.OfType<OrderReleased>()).ReleasedPrice);
    }

    [Fact]
    public void Issue4559_BidBarCannotTriggerLastStop()
    {
        ExecHarness h = new();
        Hold(h);
        BarAt(h, PriceType.Bid, "108", "106");
        Assert.Empty(h.Client.Commands);
        BarAt(h, PriceType.Last, "108", "106");
        Assert.Single(h.Client.Commands);
    }

    [Fact]
    public void Issue3688_DepthAloneMovesThroughStop()
    {
        ExecHarness h = new();
        Hold(h, TriggerType.BidAsk);
        OrderBook book = h.Cache.GetOrCreateOrderBook(Market, BookType.L2);
        foreach (ulong ask in new ulong[] { 104, 106, 107 })
        {
            book.Apply(new OrderBookDepth(Market, [new(Price.Parse("100"), Quantity.Parse("1"))],
                [new(new Price(ask, 0), Quantity.Parse("2"))], RecordFlags.None, ask, Now, Now));
            h.Bus.Publish(Topics.BookSnapshots(Market), book);
            Assert.Equal(ask < 105 ? 0 : 1, h.Client.Commands.Count);
        }
    }

    [Fact]
    public void Issue4340_DayStopsCannotCrossOvernight()
    {
        ExecHarness h = new();
        var order = Hold(h, tif: TimeInForce.Day);
        h.Clock.SetTime(Now + TimeSpan.FromDays(1));
        BarAt(h, PriceType.Last, "108", "106");
        Assert.Equal(OrderStatus.Expired, order.Status);
        Assert.Empty(h.Client.Commands);
    }

    [Theory]
    [InlineData(TradingState.Active)]
    [InlineData(TradingState.Reducing)]
    [InlineData(TradingState.Halted)]
    public void Issue5425_PolicyAppliesOnRelease(TradingState state)
    {
        ExecHarness h = new();
        OrderPolicy policy = new(h.Bus, h.Cache, h.Portfolio);
        policy.Initialize(h.Clock, NullLoggerFactory.Instance);
        var order = Hold(h);
        policy.SetTradingState(state);
        BarAt(h, PriceType.Last, "108", "106");
        Assert.Equal(state == TradingState.Active ? 1 : 0, h.Client.Commands.Count);
        if (state != TradingState.Active)
        {
            Assert.Equal(OrderStatus.Denied, h.Cache.Order(order.ClientOrderId)!.Status);
        }
    }

    private static (Order First, Order Second) Linked(TradingRuntimeHarness h, ContingencyType type, RecordingExecutionClient client)
    {
        var strategy = h.StartWithStrategy(new StrategyConfig { StrategyId = TestIds.Strategy, ManageContingentOrders = true });
        Order Leg(string id, string sibling) => LimitOrder.Create(TestOrders.Params(id, Market, OrderSide.Buy, "5.000",
            contingency: type, linked: [new ClientOrderId(sibling)]), Price.Parse("99.00"));
        var first = Leg("A", "B");
        var second = Leg("B", "A");
        foreach (var leg in new[] { first, second })
        {
            strategy.DoSubmit(leg, clientId: client.ClientId);
            client.EmitSubmitted(leg);
            client.EmitAccepted(leg, "open-" + leg.ClientOrderId);
        }

        return (first, second);
    }

    [Theory]
    [InlineData(ContingencyType.Oco)]
    [InlineData(ContingencyType.Ouo)]
    public void Issue3654_ExplicitConnectionOwnsSiblingCommand(ContingencyType type)
    {
        using TradingRuntimeHarness h = new(new OrderPolicyConfig { Bypass = true });
        RecordingExecutionClient other = new(h.TradingRuntime.Services, TestIds.Binance, clientId: "other");
        h.TradingRuntime.AddExecutionClient(other);
        var (a, b) = Linked(h, type, other);
        other.EmitFilled(a, "partial", "1.000", "99.00");
        Assert.Empty(h.Client.Commands);
        if (type == ContingencyType.Oco)
        {
            Assert.Equal(b.ClientOrderId, Assert.Single(other.Received<CancelOrder>()).ClientOrderId);
        }
        else
        {
            Assert.Equal(b.ClientOrderId, Assert.Single(other.Received<ModifyOrder>()).ClientOrderId);
        }
    }

    [Fact]
    public void Issue3656_ResizeAfterPendingAcknowledgement()
    {
        using TradingRuntimeHarness h = new(new OrderPolicyConfig { Bypass = true });
        var (a, b) = Linked(h, ContingencyType.Ouo, h.Client);
        h.Client.EmitFilled(a, "first", "1.000", "99.00");
        h.TradingRuntime.OrderCoordinator.Process(TestEvents.PendingUpdate(b));
        h.Client.EmitFilled(a, "second", "2.000", "99.00");
        Assert.Single(h.Client.Received<ModifyOrder>());
        h.TradingRuntime.OrderCoordinator.Process(TestEvents.Updated(b, "4.000"));
        Assert.Equal(new decimal[] { 4m, 2m }, h.Client.Received<ModifyOrder>().Select(c => c.Quantity!.Value.Value));
    }

    [Fact]
    public void Issue3690_OcoAcknowledgementKeepsWinnerWorking()
    {
        using TradingRuntimeHarness h = new(new OrderPolicyConfig { Bypass = true });
        var (a, b) = Linked(h, ContingencyType.Oco, h.Client);
        h.Client.EmitFilled(a, "partial", "1.000", "99.00");
        h.Client.EmitCanceled(b);
        Assert.Equal(b.ClientOrderId, Assert.Single(h.Client.Received<CancelOrder>()).ClientOrderId);
        Assert.False(h.Cache.IsOrderPendingCancelLocal(a.ClientOrderId));
    }

    [Fact]
    public void Issue4424_ValidateWholeListBeforeCaching()
    {
        using TradingRuntimeHarness h = new(new OrderPolicyConfig { Bypass = true });
        var strategy = h.StartWithStrategy();
        var own = TestOrders.Market("own", Market, OrderSide.Buy, "1");
        var foreign = TestOrders.Market("foreign", Market, OrderSide.Buy, "1", new StrategyId("OUTSIDE-004"));
        Assert.Throws<ArgumentException>(() => strategy.DoSubmitList(new OrderList(new OrderListId("bad"), [own, foreign])));
        Assert.Null(h.Cache.Order(own.ClientOrderId));
        Assert.Null(h.Cache.Order(foreign.ClientOrderId));
        strategy.DoSubmitList(new OrderList(new OrderListId("good"), [own]));
        Assert.Single(h.Client.Commands);
    }
}
