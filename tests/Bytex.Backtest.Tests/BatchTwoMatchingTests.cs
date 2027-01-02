using Bytex.Backtest.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;

namespace Bytex.Backtest.Tests;

public sealed class BatchTwoMatchingTests
{
    private static SimHarness Venue(bool book = false) => SimHarness.Spot(new SimOptions { BypassRisk = true, LiveBook = book });

    [Fact]
    public void Issue3591_AmendmentCapsTheCumulativeCostOfAQuoteOrder()
    {
        using var sim = Venue();
        Order? order = null;
        sim.Quote(100, 9m, 10m, 1m)
            .At(200, s => order = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(100), sim.Px(10), quoteQuantity: true)))
            .At(300, s => s.Modify(order!, quantity: sim.Qty(30)))
            .Quote(400, 9m, 10m, 20m).Run();
        Assert.Equal(30m, sim.Fills(order!).Sum(fill => fill.LastQty.Value * fill.LastPx.Value));
        Assert.Equal(3m, order!.FilledQuantity.Value);
    }

    [Fact]
    public void Issue3643_ConversionOnAnExhaustedTouchDoesNotShrinkTheFirstFillBudget()
    {
        using var sim = Venue();
        Order? order = null;
        sim.Quote(100, 9m, 10m, 1m)
            .At(200, s =>
            {
                s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1)));
                order = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(100), sim.Px(10), quoteQuantity: true));
                Assert.Empty(sim.Fills(order));
            })
            .Quote(400, 9m, 10m, 20m).Run();
        Assert.Equal(10m, sim.SingleFill(order!).LastQty.Value);
    }

    [Fact]
    public void Issue3593_AuctionStopsRequireACrossedTrigger()
    {
        using var sim = Venue();
        Order? hit = null;
        Order? missed = null;
        sim.Quote(100, 9m, 10m)
            .At(200, s =>
            {
                hit = s.Submit(s.Orders.StopMarket(sim.Id, OrderSide.Buy, sim.Qty(1), sim.Px(12), timeInForce: TimeInForce.AtTheOpen));
                missed = s.Submit(s.Orders.StopMarket(sim.Id, OrderSide.Buy, sim.Qty(1), sim.Px(20), timeInForce: TimeInForce.AtTheOpen));
            })
            .Bar(300, 15, 16, 14, 15).Run();
        Assert.Single(sim.Fills(hit!));
        Assert.Empty(sim.Fills(missed!));
        Assert.Equal(OrderStatus.Expired, missed!.Status);
    }

    [Fact]
    public void Issue3659_ATradeThroughDepthDisqualifiesThePassedAsk()
    {
        using var sim = Venue(book: true);
        Order? stop = null;
        sim.BookDepth(100, 99m, 101m, 5m, 2)
            .At(200, s => stop = s.Submit(s.Orders.StopMarket(sim.Id, OrderSide.Buy, sim.Qty(1), sim.Px(103), TriggerType.LastPrice)))
            .Trade(300, 105m, 1m, AggressorSide.Buyer).Run();
        Assert.Single(stop!.Events.OfType<OrderTriggered>());
        Assert.DoesNotContain(sim.Fills(stop), fill => fill.LastPx.Value < 105m);
    }

    [Fact]
    public void Issue3713_TrailingMarketAndLimitExposeActivationWhenTheirGateOpens()
    {
        using var sim = Venue();
        TrailingStopMarketOrder? market = null;
        TrailingStopLimitOrder? limit = null;
        bool before = false;
        sim.Quote(100, 99m, 100m)
            .At(200, s =>
            {
                market = s.Submit(s.Orders.TrailingStopMarket(sim.Id, OrderSide.Buy, sim.Qty(1), 2m, activationPrice: sim.Px(95)));
                limit = s.Submit(s.Orders.TrailingStopLimit(sim.Id, OrderSide.Buy, sim.Qty(1), 2m, 1m, activationPrice: sim.Px(95)));
                before = market.IsActivated || limit.IsActivated;
            })
            .Quote(300, 93m, 94m).Run();
        Assert.False(before);
        Assert.True(market!.IsActivated);
        Assert.True(limit!.IsActivated);
    }

    [Fact]
    public void Issue4616_BidAskTriggerWaitsForItsOwnSide()
    {
        using var sim = Venue();
        Order? order = null;
        sim.Trade(100, 90m)
            .At(200, s => order = s.Submit(s.Orders.StopMarket(sim.Id, OrderSide.Buy, sim.Qty(1), sim.Px(100), TriggerType.BidAsk)))
            .Trade(300, 105m).Quote(400, 99m, 101m).Run();
        Assert.Equal(Scripted.Ms(400), Assert.Single(order!.Events.OfType<OrderTriggered>()).EventTime);
        Assert.Equal(Scripted.Ms(400), sim.SingleFill(order).EventTime);
    }

    [Theory]
    [InlineData(PriceType.Ask, OrderSide.Buy, 105)]
    [InlineData(PriceType.Bid, OrderSide.Sell, 95)]
    public void BidAskStopTriggersOnItsOwnSidesBars(PriceType side, OrderSide orderSide, decimal trigger)
    {
        using var sim = Venue();
        var series = new CandleSeries(sim.Id, new SamplingRule(1, SamplingMethod.Minute, side));
        Bar Candle(long atMs, decimal open, decimal high, decimal low, decimal close) =>
            new(series, sim.Px(open), sim.Px(high), sim.Px(low), sim.Px(close), sim.Qty(1_000), Scripted.Ms(atMs), Scripted.Ms(atMs));
        Order? order = null;
        sim.Engine.AddData([Candle(60_000, 100, 101, 99, 100)]);
        sim.At(61_000, s => order = s.Submit(s.Orders.StopMarket(sim.Id, orderSide, sim.Qty(1), sim.Px(trigger), TriggerType.BidAsk)));
        sim.Engine.AddData([Candle(120_000, 100, 110, 90, 100)]);
        sim.Run();
        Assert.Single(order!.Events.OfType<OrderTriggered>());
        Assert.Single(sim.Fills(order));
    }

    [Fact]
    public void Issue4782_TriggeredRemainderKeepsTakingUntilItStopsCrossing()
    {
        using var sim = Venue();
        Order? order = null;
        sim.Quote(100, 99m, 100m)
            .At(200, s => order = s.Submit(s.Orders.StopLimit(sim.Id, OrderSide.Buy, sim.Qty(2), sim.Px(105), sim.Px(102))))
            .Bar(300, 100, 103, 100, 103, 10m).Quote(400, 102, 103, 4m).Run();
        var fills = sim.Fills(order!);
        Assert.Equal(2, fills.Count);
        Assert.All(fills, fill => Assert.Equal(LiquiditySide.Taker, fill.LiquiditySide));
        Assert.Equal(103m, fills[^1].LastPx.Value);
    }

    [Fact]
    public void Issue5016_PriceTierOffsetsAreDiagnosedBeforeMatching()
    {
        using var sim = Venue();
        Order? order = null;
        sim.Quote(100, 99m, 100m)
            .At(200, s => order = s.Submit(s.Orders.TrailingStopMarket(sim.Id, OrderSide.Sell, sim.Qty(1), 1m, TrailingOffsetType.PriceTier)))
            .Quote(300, 96m, 97m).Run();
        Assert.Contains("offset", Assert.IsType<OrderRejected>(order!.LastEvent).Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(sim.Fills(order));
    }

    [Fact]
    public void Issue5147_AMarkCanTriggerATouchedMarketBeforeAnyExecutableQuote()
    {
        using var sim = Venue();
        Order? order = null;
        sim.Engine.AddData([new MarkPriceUpdate(sim.Id, sim.Px(99), Scripted.Ms(100), Scripted.Ms(100)),
            new MarkPriceUpdate(sim.Id, sim.Px(94), Scripted.Ms(300), Scripted.Ms(300))]);
        sim.At(200, s => order = s.Submit(s.Orders.MarketIfTouched(sim.Id, OrderSide.Buy, sim.Qty(1), sim.Px(95), TriggerType.MarkPrice)))
            .Quote(400, 96m, 97m).Run();
        Assert.Equal(Scripted.Ms(300), Assert.Single(order!.Events.OfType<OrderTriggered>()).EventTime);
        Assert.Equal(Scripted.Ms(400), sim.SingleFill(order).EventTime);
    }

    [Fact]
    public void Issue5151_L1DisplaySizeDecreasesTheSizeAhead()
    {
        using var sim = Venue(book: true);
        Order? order = null;
        decimal? initial = null, after = null;
        sim.Quote(100, 99m, 100m, 8)
            .At(200, s =>
            {
                order = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1), sim.Px(99)));
                initial = sim.Exchange.SizeAhead(order);
            })
            .Quote(300, 99m, 100m, 3).At(350, _ => after = sim.Exchange.SizeAhead(order!))
            .Quote(400, 99m, 100m, 3).Run();
        Assert.Equal(8m, initial);
        Assert.Equal(3m, after);
    }

    [Fact]
    public void Issue5154_NewQueuePlacementIsVisibleDuringTheAmendmentCallback()
    {
        using var sim = Venue(book: true);
        Order? order = null;
        decimal? observed = null;
        sim.Engine.TradingRuntime.MessageBus.Subscribe("events.*", message =>
        {
            if (message is OrderUpdated update && order is not null && update.ClientOrderId == order.ClientOrderId)
            {
                observed = sim.Exchange.SizeAhead(order);
            }
        });
        sim.Book(100, 95m, 110m, 6)
            .At(200, s => order = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1), sim.Px(93))))
            .At(300, s => s.Modify(order!, price: sim.Px(95)))
            .Book(400, 95m, 110m, 6).Run();
        Assert.Equal(6m, observed);
        Assert.Equal(6m, sim.Exchange.SizeAhead(order!));
    }

    [Fact]
    public void Issue5805_TrailingStopWithExplicitMarketableTriggerIsRejectedOnArrival()
    {
        using var sim = Venue();
        Order? crossed = null, resting = null;
        sim.Quote(100, 99m, 100m)
            .At(200, s =>
            {
                crossed = s.Submit(s.Orders.TrailingStopMarket(sim.Id, OrderSide.Buy, sim.Qty(1), 2m, triggerPrice: sim.Px(99)));
                resting = s.Submit(s.Orders.TrailingStopMarket(sim.Id, OrderSide.Buy, sim.Qty(1), 2m, triggerPrice: sim.Px(102)));
            }).Quote(300, 99m, 100m).Run();
        Assert.Equal(OrderStatus.Rejected, crossed!.Status);
        Assert.Equal(OrderStatus.Accepted, resting!.Status);
    }

    [Fact]
    public void Issue5812_OnlyGtdOrdersObeyAnExplicitTimestamp()
    {
        using var sim = Venue();
        Order? goodTilCancel = null, dated = null;
        sim.Quote(100, 99m, 100m)
            .At(200, s =>
            {
                goodTilCancel = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1), sim.Px(92), expireTime: Scripted.Ms(250)));
                dated = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1), sim.Px(92), TimeInForce.Gtd, Scripted.Ms(250)));
            }).Quote(300, 99m, 100m).Run();
        Assert.Equal(OrderStatus.Accepted, goodTilCancel!.Status);
        Assert.Equal(OrderStatus.Expired, dated!.Status);
    }

    [Fact]
    public void Issue5940_RestingLimitConsumesMultipleEligibleDepthLevelsOnce()
    {
        using var sim = Venue(book: true);
        Order? order = null;
        sim.BookDepth(100, 95m, 105m, 1m, 3)
            .At(200, s => order = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(4), sim.Px(101))))
            .BookSnapshot(300, 95m, 100m, 1m, 3).Run();
        var fills = sim.Fills(order!);
        Assert.Equal(3m, fills.Sum(f => f.LastQty.Value));
        Assert.All(fills, f => Assert.Equal(LiquiditySide.Maker, f.LiquiditySide));
        Assert.Equal(1m, order!.LeavesQuantity.Value);
    }

    [Fact]
    public void Issue5984_TighteningALimitInsideTheFirstFillStopsTheOldWalk()
    {
        using var sim = Venue(book: true);
        Order? order = null;
        bool changed = false;
        sim.Engine.TradingRuntime.MessageBus.Subscribe("events.*", message =>
        {
            if (changed || order is null || message is not OrderFilled fill || fill.ClientOrderId != order.ClientOrderId) { return; }
            changed = true;
            sim.Strategy.Modify(order, price: sim.Px(100));
        });
        sim.BookDepth(100, 95m, 100m, 1m, 3)
            .At(200, s =>
            {
                order = s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(3), sim.Px(102));
                s.Submit(order);
            }).Trade(300, 103m).Run();
        Assert.True(changed);
        Assert.All(sim.Fills(order!), fill => Assert.True(fill.LastPx.Value <= 100m));
        Assert.Equal(2m, order!.LeavesQuantity.Value);
    }

    [Fact]
    public void Issue5934_BracketRejectsPostOnlyTargetsThatMustTakeAtTheirTrigger()
    {
        using var sim = Venue();
        Assert.Throws<ArgumentException>(() => sim.Strategy.Orders.BracketOrder(sim.Id, OrderSide.Buy,
            sim.Qty(1), sim.Px(90), sim.Px(110), takeProfitType: OrderType.LimitIfTouched));
        OrderList valid = sim.Strategy.Orders.BracketOrder(sim.Id, OrderSide.Buy, sim.Qty(1),
            sim.Px(90), sim.Px(110), takeProfitType: OrderType.LimitIfTouched, takeProfitPostOnly: false);
        Assert.False(valid.Orders[^1].IsPostOnly);
    }
}
