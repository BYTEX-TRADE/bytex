using Bytex.Backtest.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;

namespace Bytex.Backtest.Tests;

public sealed class BatchTwoVenueTests
{
    private static SimOptions Margin(decimal wallet = 1_000_000m, OmsType oms = OmsType.Netting) => new()
    {
        BypassRisk = true, AccountType = AccountType.Margin, OmsType = oms,
        FeeModel = new FixedFeeModel(Money.Zero(Currencies.USDT)), DefaultLeverage = 20m,
        StartingBalances = [new Money(wallet, Currencies.USDT)],
    };

    private static OrderList Bracket(SimHarness sim, ScriptedStrategy strategy, TimeInForce exitTime = TimeInForce.Gtc,
        UnixNanos? expiry = null, bool reducing = true)
    {
        var list = strategy.Orders.BracketOrder(sim.Id, OrderSide.Buy, sim.Qty(1), sim.Px(70), sim.Px(120), sim.Px(90),
            entryType: OrderType.Limit);
        Order target = list.Orders[^1];
        var parameters = strategy.Orders.Limit(sim.Id, target.Side, target.Quantity, target.Price!.Value,
            timeInForce: exitTime, expireTime: expiry);
        var replacement = new LimitOrder(target.InitEvent with
        {
            TimeInForce = exitTime, ReduceOnly = reducing, Options = parameters.InitEvent.Options,
        });
        return new OrderList(list.Id, [list.First, list.Orders[1], replacement]);
    }

    [Fact]
    public void Issue3461_HeldGtdChildExpiresWhileItsGtcEntryStillRests()
    {
        using var sim = SimHarness.Perp(Margin());
        OrderList? bracket = null;
        OrderStatus? waiting = null;
        sim.Quote(100, 99m, 100m).At(200, s => bracket = s.SubmitList(Bracket(sim, s, TimeInForce.Gtd, Scripted.Ms(350))))
            .At(400, _ => waiting = bracket!.Orders[^1].Status).Quote(500, 89m, 90m).Run();
        Assert.Equal(OrderStatus.Expired, waiting);
        Assert.Equal(Scripted.Ms(350), bracket!.Orders[^1].TsClosed);
        Assert.Empty(sim.Fills(bracket.Orders[^1]));
        Assert.Equal(OrderStatus.Filled, bracket.First.Status);
    }

    [Fact]
    public void Issue4768_HeldDayChildCannotSurviveItsSessionBoundary()
    {
        using var sim = SimHarness.Perp(Margin() with { Session = TradingSession.EndingAt(TimeSpan.FromMilliseconds(350)) });
        OrderList? bracket = null;
        OrderStatus? beforeNextFill = null;
        sim.Quote(100, 99m, 100m).At(200, s => bracket = s.SubmitList(Bracket(sim, s, TimeInForce.Day)))
            .At(400, _ => beforeNextFill = bracket!.Orders[^1].Status).Quote(500, 89m, 90m).Run();
        Assert.Equal(OrderStatus.Expired, beforeNextFill);
        Assert.Equal(Scripted.Ms(350), bracket!.Orders[^1].TsClosed);
        Assert.DoesNotContain(sim.Exchange.GenerateMassStatus().OrderReports, r => r.ClientOrderId == bracket.Orders[^1].ClientOrderId);
    }

    [Fact]
    public void Issue3495_QuietVenueAdvancesToBothDatedAndSessionExpiries()
    {
        using var sim = SimHarness.Spot(new SimOptions { Session = TradingSession.EndingAt(TimeSpan.FromMilliseconds(350)) });
        Order? dated = null, day = null;
        (OrderStatus, OrderStatus)? observed = null;
        sim.Quote(100, 99m, 100m).At(200, s =>
        {
            dated = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1), sim.Px(80), TimeInForce.Gtd, Scripted.Ms(300)));
            day = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1), sim.Px(80), TimeInForce.Day));
        }).At(450, _ => observed = (dated!.Status, day!.Status)).Quote(500, 99m, 100m).Run();
        Assert.Equal((OrderStatus.Expired, OrderStatus.Expired), observed);
        Assert.Equal((Scripted.Ms(300), Scripted.Ms(350)), (dated!.TsClosed, day!.TsClosed));
    }

    [Fact]
    public void Issue3479_ActivatingAChildReleasesItsOpeningMarginWhenItNowReduces()
    {
        using var sim = SimHarness.Perp(Margin(200m) with { DefaultLeverage = 1m });
        Order? extra = null;
        sim.Quote(100, 99m, 100m).At(200, s => s.SubmitList(Bracket(sim, s, reducing: false)))
            .Quote(300, 89m, 90m).At(400, s => extra = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1), sim.Px(70))))
            .Quote(500, 89m, 90m).Run();
        Assert.Equal(OrderStatus.Accepted, extra!.Status);
    }

    [Fact]
    public void Issue3481_RolloverChargesEachSideOfAZeroNetHedge()
    {
        using var sim = SimHarness.Perp(Margin(oms: OmsType.Hedging) with
        {
            Modules = [new RolloverInterestModule(TimeSpan.FromSeconds(1), .01m, .02m)],
        });
        sim.Quote(100, 100m, 100m)
            .At(200, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1))))
            .At(300, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Sell, sim.Qty(1))))
            .Quote(1500, 100m, 100m).Run();
        Assert.Equal(0m, sim.Exchange.NetPosition(sim.Id));
        Assert.Equal(new[] { -2m, -1m }, sim.Exchange.ModuleCharges.Select(c => c.Amount.Amount).Order());
    }

    [Fact]
    public void Issue3694_MarkCandlesCannotExecuteOrdinaryLimits()
    {
        using var sim = SimHarness.Spot();
        Order? order = null;
        var mark = Scripted.Bar(sim.Instrument, 300, 90, 92, 88, 91) with
        {
            CandleSeries = new CandleSeries(sim.Id, new SamplingRule(1, SamplingMethod.Minute, PriceType.Mark)),
        };
        sim.Engine.AddData([mark]);
        sim.Quote(100, 99m, 100m).At(200, s => order = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1), sim.Px(94))))
            .Bar(400, 95, 96, 93, 94).Run();
        Assert.Equal(Scripted.Ms(400), sim.SingleFill(order!).EventTime);
    }

    [Fact]
    public void Issue4013_AnUnpricedPartialMarketRemainderCancelsLegally()
    {
        using var sim = SimHarness.Spot(new SimOptions { BarVolumeShare = .1m });
        Order? partial = null;
        sim.Engine.AddData([new OrderBookDepth(sim.Id, [new(sim.Px(99), sim.Qty(2), 1)], [],
            RecordFlags.Snapshot, 1, Scripted.Ms(300), Scripted.Ms(300))]);
        sim.Bar(100, 100, 100, 100, 100, 10).At(200, s => partial = s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(3)))).Run();
        Assert.Equal(1m, partial!.FilledQuantity.Value);
        Assert.Equal(OrderStatus.Canceled, partial.Status);
        Assert.DoesNotContain(partial.Events, e => e is OrderRejected);
    }

    [Fact]
    public void Issue4473_OuoSiblingTracksPartialFillsOnMargin()
    {
        using var sim = SimHarness.Perp(Margin());
        OrderList? bracket = null;
        sim.Quote(100, 99m, 100m).At(200, s => bracket = s.SubmitList(s.Orders.BracketOrder(sim.Id, OrderSide.Buy,
            sim.Qty(3), sim.Px(90), sim.Px(110), takeProfitPostOnly: false)))
            .Quote(300, 110m, 111m, 1m).Run();
        Assert.Equal(1m, bracket!.Orders[^1].FilledQuantity.Value);
        Assert.Equal(2m, bracket.Orders[1].LeavesQuantity.Value);
    }

    [Fact]
    public void Issue4535_NettedOutHedgeLegsCannotBeOverwrittenByAggregateRestore()
    {
        using var sim = SimHarness.Perp(Margin(oms: OmsType.Hedging));
        sim.Quote(100, 100, 100)
            .At(200, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1))))
            .At(300, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Sell, sim.Qty(1))))
            .Quote(400, 100, 100).Run();
        Assert.Equal(0m, sim.Exchange.NetPosition(sim.Id));
        Assert.Throws<InvalidOperationException>(() => sim.Exchange.RestorePosition(sim.Id, 3m, 110m));
        Assert.Equal(2, sim.Exchange.GenerateMassStatus().PositionReports.Count);
    }

    [Fact]
    public void Issue4596_NegativeLatencyComponentsAreRejectedBeforePlacement()
    {
        Assert.ThrowsAny<ArgumentException>(() =>
        {
            using var invalid = SimHarness.Spot(new SimOptions { LatencyModel = new LatencyModel(TimeSpan.FromSeconds(1),
                TimeSpan.FromMilliseconds(-1), default, default) });
        });
        foreach (int delay in new[] { 0, 5 })
        {
            using var sim = SimHarness.Spot(new SimOptions { LatencyModel = LatencyModel.Uniform(TimeSpan.FromMilliseconds(delay)) });
            Order? order = null;
            sim.Quote(100, 99, 100).At(200, s => order = s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1))))
                .Quote(300, 99, 100).Run();
            Assert.Equal(Scripted.Ms(200 + delay), sim.SingleFill(order!).EventTime);
        }
    }

    [Fact]
    public void Issue4605_BarParticipationIsALegalFractionOfVolume()
    {
        foreach (decimal bad in new[] { -.01m, 1.01m })
        {
            Assert.ThrowsAny<ArgumentException>(() => { using var invalid = SimHarness.Spot(new SimOptions { BarVolumeShare = bad }); });
        }
        using var sim = SimHarness.Spot(new SimOptions { BarVolumeShare = .25m });
        Order? order = null;
        sim.Bar(100, 10, 10, 10, 10, 8).At(200, s => order = s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(5))))
            .Bar(400, 10, 10, 10, 10, 8).Run();
        Assert.Equal(4m, order!.FilledQuantity.Value);
    }

    [Fact]
    public void Issue5014_TriggeredReduceOnlyRemainderRetiresWhenExposureIsGone()
    {
        using var sim = SimHarness.Perp(Margin() with { LiveBook = true });
        Order? closing = null;
        sim.BookDepth(100, 99, 100, 5, 2).At(200, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1))))
            .At(220, s => closing = s.Submit(s.Orders.StopLimit(sim.Id, OrderSide.Sell, sim.Qty(1), sim.Px(92), sim.Px(95), reduceOnly: true)))
            .At(240, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Sell, sim.Qty(1))))
            .BookSnapshot(300, 93, 94, 5, 2).Run();
        Assert.Equal(OrderStatus.Canceled, closing!.Status);
        Assert.Empty(sim.Fills(closing));
    }

    [Fact]
    public void Issue5824_CancelAllWithdrawsOnlyTheSubmissionsAlreadyInFlight()
    {
        using var sim = SimHarness.Spot(new SimOptions { LatencyModel = new LatencyModel(default, TimeSpan.FromMilliseconds(100), default, default) });
        Order? prior = null, after = null;
        sim.Quote(100, 99, 100)
            .At(200, s => prior = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1), sim.Px(100))))
            .At(230, s => s.CancelAll(sim.Id))
            .At(250, s => after = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1), sim.Px(100))))
            .Quote(500, 99, 100).Run();
        Assert.Equal(OrderStatus.Canceled, prior!.Status);
        Assert.Empty(sim.Fills(prior));
        Assert.Equal(OrderStatus.Filled, after!.Status);
    }

    [Fact]
    public void Issue5838_NamedHedgeReductionDoesNotReserveNewOpeningMargin()
    {
        using var sim = SimHarness.Perp(Margin(6m, OmsType.Hedging));
        Order? close = null;
        sim.Quote(100, 100, 100)
            .At(200, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1))))
            .At(300, s => close = s.Submit(s.Orders.Market(sim.Id, OrderSide.Sell, sim.Qty(1)), Assert.Single(s.Store.PositionsOpen()).Id))
            .Quote(400, 100, 100).Run();
        Assert.Equal(OrderStatus.Filled, close!.Status);
        Assert.Empty(sim.Exchange.GenerateMassStatus().PositionReports);
    }

    private static TieredMarginModel Tiers() => new([new MarginTier(0, .1m, .05m), new MarginTier(150, .5m, .25m)]);

    [Fact]
    public void Issue5926_IncreasingANamedHedgeUsesTheCombinedMarginTier()
    {
        using var sim = SimHarness.Perp(Margin(45m, OmsType.Hedging) with { MarginModel = Tiers() });
        Order? add = null;
        sim.Quote(100, 100, 100).At(200, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1))))
            .At(300, s => add = s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1)), Assert.Single(s.Store.PositionsOpen()).Id))
            .Quote(400, 100, 100).Run();
        Assert.Equal(OrderStatus.Rejected, add!.Status);
        Assert.Equal(1m, Assert.Single(sim.Exchange.GenerateMassStatus().PositionReports).SignedQuantity);
    }

    [Fact]
    public void Issue5928_PostOnlyCashBuyCanUseItsApplicableMakerFee()
    {
        using var sim = SimHarness.Spot(new SimOptions { BypassRisk = true, StartingBalances = [new Money(100m, Currencies.USDT)],
            FeeModel = new RateFeeModel(0m, .1m) });
        Order? order = null;
        sim.Quote(100, 99, 105).At(200, s => order = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1), sim.Px(100), postOnly: true)))
            .Trade(300, 99, 1, AggressorSide.Seller).Run();
        Assert.Equal(OrderStatus.Filled, order!.Status);
        Assert.Equal(0m, sim.SingleFill(order).Commission.Amount);
        Assert.Equal(0m, sim.Balance(Currencies.USDT));
    }

    [Fact]
    public void Issue5942_AnnouncedPostOnlyExitCanFillOnActivation()
    {
        using var sim = SimHarness.Perp(Margin());
        OrderList? basket = null;
        sim.Quote(100, 100, 101).At(200, s => basket = s.SubmitList(s.Orders.BracketOrder(sim.Id, OrderSide.Buy, sim.Qty(1),
            sim.Px(90), sim.Px(99), takeProfitPostOnly: true))).Quote(400, 100, 101).Run();
        var target = basket!.Orders[^1];
        Assert.Equal(OrderStatus.Filled, target.Status);
        Assert.Equal(LiquiditySide.Maker, sim.SingleFill(target).LiquiditySide);
        Assert.DoesNotContain(target.Events, e => e is OrderRejected);
    }

    [Fact]
    public void Issue5955_SecondFlatFeeCannotOverdrawACashWallet()
    {
        using var sim = SimHarness.Spot(new SimOptions { BypassRisk = true, StartingBalances = [new Money(21m, Currencies.USDT)],
            FeeModel = new FixedFeeModel(new Money(1m, Currencies.USDT)) });
        Order? order = null;
        sim.Quote(100, 9m, 10m, 1).At(200, s => order = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(2), sim.Px(10))))
            .Quote(300, 9m, 10m, 1).Run();
        Assert.Equal(1m, order!.FilledQuantity.Value);
        Assert.Equal(OrderStatus.Canceled, order.Status);
        Assert.Equal(10m, sim.Balance(Currencies.USDT));
        Assert.Equal(0m, sim.Account.BalanceLocked(Currencies.USDT)?.Amount);
    }

    [Fact]
    public void Issue5988_CommandFillAssessesMaintenanceBeforeTheNextPrice()
    {
        using var sim = SimHarness.Perp(Margin(10m));
        int atSubmission = 0;
        sim.Quote(100, 50m, 100m).At(200, s =>
        {
            s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1)));
            atSubmission = sim.Exchange.Liquidations.Count;
        }).Quote(400, 50m, 100m).Run();
        Assert.Equal(1, atSubmission);
        Assert.Equal(Scripted.Ms(200), Assert.Single(sim.Exchange.Liquidations).EventTime);
    }

    [Fact]
    public void Tier_holds_follow_the_surviving_order_when_the_other_bid_leaves_after_a_cancel()
    {
        using var sim = SimHarness.Perp(Margin(100m) with { MarginModel = Tiers() });
        Order? first = null, second = null, replacement = null;
        decimal? before = null, after = null;
        sim.Quote(100, 99, 110).At(200, s =>
        {
            first = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1), sim.Px(100)));
            second = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1), sim.Px(100)));
        }).At(250, s =>
        {
            before = sim.Account.BalanceLocked(Currencies.USDT)?.Amount;
            s.Cancel(first!);
        }).At(300, s =>
        {
            after = sim.Account.BalanceLocked(Currencies.USDT)?.Amount;
            replacement = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1), sim.Px(100)));
        }).Quote(400, 99, 110).Run();

        Assert.Equal(OrderStatus.Canceled, first!.Status);
        Assert.Equal(OrderStatus.Accepted, second!.Status);
        Assert.Equal(100m, before);
        Assert.Equal(10m, after);
        Assert.Equal(OrderStatus.Accepted, replacement!.Status);
        Assert.Equal(100m, sim.Account.BalanceLocked(Currencies.USDT)?.Amount);
    }

    [Fact]
    public void Tier_holds_follow_the_surviving_order_when_the_other_bid_leaves_after_a_fill()
    {
        using var sim = SimHarness.Perp(Margin(150m) with { MarginModel = Tiers() });
        Order? lower = null, higher = null;
        sim.Quote(100, 99, 110).At(200, s =>
        {
            lower = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1), sim.Px(99)));
            higher = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1), sim.Px(101)));
        }).Quote(300, 100, 101).Run();

        Assert.Equal(OrderStatus.Accepted, lower!.Status);
        Assert.Equal(OrderStatus.Filled, higher!.Status);
        Assert.Equal(1m, sim.Exchange.NetPosition(sim.Id));
        Assert.Equal(100m, sim.Account.BalanceLocked(Currencies.USDT)?.Amount);
    }

    [Fact]
    public void Issue6011_SameDirectionPendingOrdersShareTheAttainableMarginTier()
    {
        using var sim = SimHarness.Perp(Margin(45m) with { MarginModel = Tiers() });
        Order? first = null, second = null;
        sim.Quote(100, 99, 110).At(200, s =>
        {
            first = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1), sim.Px(100)));
            second = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1), sim.Px(100)));
        }).Quote(400, 99, 110).Run();
        Assert.Equal(OrderStatus.Accepted, first!.Status);
        Assert.Equal(OrderStatus.Rejected, second!.Status);
    }
}
