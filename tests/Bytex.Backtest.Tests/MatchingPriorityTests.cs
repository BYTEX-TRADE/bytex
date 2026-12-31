using Bytex.Backtest.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;

namespace Bytex.Backtest.Tests;

public sealed class MatchingPriorityTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Issue2441_AmendingThroughTheTouchUsesTheSameRuleAsNewStops(bool reject)
    {
        using var sim = SimHarness.Spot(new SimOptions { RejectStopOrdersAtMarket = reject, BypassRisk = true });
        StopMarketOrder? active = null, newStop = null;
        sim.Quote(100, 99m, 100m)
            .At(200, s =>
            {
                active = s.Submit(s.Orders.StopMarket(sim.Id, OrderSide.Buy, sim.Qty(1), sim.Px(110)));
                newStop = s.Submit(s.Orders.StopMarket(sim.Id, OrderSide.Buy, sim.Qty(1), sim.Px(95)));
            })
            .At(300, s => s.Modify(active!, triggerPrice: sim.Px(95)))
            .Quote(400, 99m, 100m).Run();
        Assert.Equal(reject ? OrderStatus.Rejected : OrderStatus.Filled, newStop!.Status);
        Assert.Equal(reject ? OrderStatus.Accepted : OrderStatus.Filled, active!.Status);
        Assert.Equal(reject ? 110m : 95m, active.TriggerPrice?.Value);
        Assert.Equal(reject, active.Events.OfType<OrderModifyRejected>().Any());
    }

    [Fact]
    public void Issue2879_SignalBarCannotReplenishConsumedDepth()
    {
        using var sim = SimHarness.Spot(new SimOptions { BypassRisk = true, LiveBook = true });
        Order? first = null, second = null, fresh = null;
        sim.BookDepth(1000, 99m, 100m, 1m, 1)
            .At(1500, s => first = s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1))))
            .Bar(120000, 99m, 99m, 99m, 99m, 0m)
            .At(121000, s => second = s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1))))
            .BookSnapshot(122000, 99m, 100m, 1m, 1)
            .At(123000, s => fresh = s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1))))
            .Quote(124000, 99m, 100m).Run();
        Assert.Equal(1m, sim.SingleFill(first!).LastQty.Value);
        Assert.Empty(sim.Fills(second!));
        Assert.Equal(1m, sim.SingleFill(fresh!).LastQty.Value);
    }

    [Fact]
    public void Issue2984_ActivatedLimitJoinsBehindAnAlreadyRestingOrder()
    {
        using var sim = SimHarness.Spot(new SimOptions { BypassRisk = true });
        Order? stop = null, limit = null;
        sim.Quote(100, 98m, 100m)
            .At(200, s => stop = s.Submit(s.Orders.StopLimit(sim.Id, OrderSide.Buy, sim.Qty(1), sim.Px(99), sim.Px(101))))
            .At(300, s => limit = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1), sim.Px(99))))
            .Quote(400, 98m, 101m)
            .At(450, _ =>
            {
                Assert.Equal(1, sim.Exchange.QueuePosition(limit!));
                Assert.Equal(2, sim.Exchange.QueuePosition(stop!));
            })
            .Trade(500, 99m, 1m, AggressorSide.Seller).Run();
        Assert.Single(sim.Fills(limit!));
        Assert.Empty(sim.Fills(stop!));
        Assert.Equal(1, sim.Exchange.QueuePosition(stop!));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Issue3040_EquivalentPriceRetainsRankButSizeGrowthRejoins(bool grow)
    {
        using var sim = SimHarness.Spot();
        Order? first = null, second = null;
        sim.Book(100, 99m, 101m)
            .At(200, s =>
            {
                first = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1), Price.Parse("100.00")));
                second = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1), Price.Parse("100.00")));
            })
            .At(300, s => s.Modify(first!, price: Price.Parse("100"), quantity: grow ? sim.Qty(2) : null))
            .Trade(400, 100m, 1m, AggressorSide.Seller).Run();
        Assert.Single(sim.Fills((grow ? second : first)!));
        Assert.Empty(sim.Fills((grow ? first : second)!));
    }

    [Theory]
    [InlineData(OrderSide.Buy)]
    [InlineData(OrderSide.Sell)]
    public void Issue3093_SharedQuoteFillsBestPriceThenEarliestRestingPeer(OrderSide side)
    {
        using var sim = SimHarness.Spot();
        Order? worse = null, first = null, next = null;
        bool buy = side == OrderSide.Buy;
        sim.Quote(100, 98m, 102m, 1m)
            .At(200, s =>
            {
                worse = s.Submit(s.Orders.Limit(sim.Id, side, sim.Qty(1), sim.Px(buy ? 99 : 101)));
                first = s.Submit(s.Orders.Limit(sim.Id, side, sim.Qty(1), sim.Px(100)));
                next = s.Submit(s.Orders.Limit(sim.Id, side, sim.Qty(1), sim.Px(100)));
            })
            .Quote(300, buy ? 98m : 101.5m, buy ? 98.5m : 102m, 1m).Run();
        Assert.Single(sim.Fills(first!));
        Assert.Empty(sim.Fills(next!));
        Assert.Empty(sim.Fills(worse!));
    }

    private static CurrencyPair Spot(Quantity step, Price tick, Money? minimum = null, Currency? quote = null) =>
        new(new InstrumentSpec
        {
            Id = TestInstruments.Spot().Id, AssetClass = AssetClass.Crypto, InstrumentClass = InstrumentClass.Spot,
            BaseCurrency = Currencies.BTC, QuoteCurrency = quote ?? Currencies.USDT, SizePrecision = step.Precision,
            PricePrecision = tick.Precision, SizeIncrement = step, PriceIncrement = tick,
            MinQuantity = step, MinNotional = minimum,
        });

    [Fact]
    public void Issue2953_TwapSelectsFeasibleLotsForTheLimitNotional()
    {
        using var sim = SimHarness.For(Spot(Quantity.Parse("0.001"), Price.Parse("0.01"), new Money(3m, Currencies.USDT)), new SimOptions());
        var twap = new TwapSchedule(new TwapScheduleConfig { Horizon = TimeSpan.FromSeconds(10), Interval = TimeSpan.FromSeconds(1) });
        sim.Engine.AddOrderSchedule(twap);
        sim.Quote(100, 999m, 1001m)
            .At(200, s => s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(.011m), sim.Px(1000m),
                orderScheduleId: TwapSchedule.DefaultOrderScheduleId)))
            .Quote(11000, 999m, 1001m).Run();
        var children = sim.Engine.Cache.Orders().Where(o => o.IsSpawned).ToArray();
        Assert.Equal(new decimal[] { .003m, .004m, .004m }, children.Select(o => o.Quantity.Value).Order());
        Assert.All(children, child => Assert.Equal(OrderStatus.Accepted, child.Status));
        Assert.Equal(.011m, children.Sum(c => c.Quantity.Value));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Issue2990_ReleaseReportsSizingPriceIndependentlyOfExecution(bool limit)
    {
        using var sim = SimHarness.Spot();
        Order? held = null;
        sim.Quote(100, 49999m, 50000m).At(150, s =>
        {
            held = limit
                ? s.Orders.StopLimit(sim.Id, OrderSide.Buy, sim.Qty(1), sim.Px(51200), sim.Px(51000), emulationTrigger: TriggerType.BidAsk)
                : s.Orders.StopMarket(sim.Id, OrderSide.Buy, sim.Qty(1), sim.Px(51000), emulationTrigger: TriggerType.BidAsk);
            held.SetSizingReferencePrice(50000.25m);
            s.Submit(held);
        }).Quote(250, 51099, 51100).Run();
        var result = Assert.Single(sim.Engine.GetResult().Orders, o => o.ClientOrderId == held!.ClientOrderId);
        Assert.Equal(50000.25m, result.EstimatedQuoteNotional?.Amount);
        Assert.Equal(51100m, result.ExecutedQuoteNotional?.Amount);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Issue2905_ExecutedNotionalRoundsOnceAcrossSplitFills(bool split)
    {
        using var sim = SimHarness.For(Spot(Quantity.Parse("0.00001"), Price.Parse("0.00001"), quote: Currencies.USD),
            new SimOptions { StartingBalances = [new Money(1000, Currencies.USD)] });
        Order? order = null;
        sim.Quote(100, 49m, 50.00401m, split ? 1m : 3m)
            .At(200, s => order = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(3m), sim.Px(50.00401m))))
            .Quote(300, 49m, 50.00401m, 1m)
            .Quote(400, 49m, 50.00401m, 1m).Run();
        Assert.Equal(split ? 3 : 1, sim.Fills(order!).Count);
        var row = Assert.Single(sim.Engine.GetResult().Orders);
        Assert.Equal(150.01m, row.ExecutedQuoteNotional?.Amount);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Issue3036_ExitReasonDistinguishesLiquidationsFromVoluntaryCloses(bool liquidate)
    {
        using var sim = SimHarness.Perp(new SimOptions { StartingBalances = [new Money(2600m, Currencies.USDT)],
            DefaultLeverage = 20m, FeeModel = new FixedFeeModel(Money.Zero(Currencies.USDT)) });
        sim.Quote(1000, 50000, 50000).At(1100, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1))));
        if (!liquidate) { sim.At(1500, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Sell, sim.Qty(1), reduceOnly: true))); }
        sim.Quote(2100, 47400m, 47400m).Quote(2200, 47300m, 47300m).Run();
        Assert.Equal(liquidate ? 1 : 0, sim.Exchange.Liquidations.Count);
        Assert.Equal(liquidate ? "liquidation" : "market", Assert.Single(sim.Engine.GetResult().Positions).ExitReason);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Issue3067_ConditionalOrderCreatedInTheFillCallbackUsesCurrentTouch(bool limit)
    {
        using var sim = SimHarness.Spot();
        Order? child = null;
        sim.Engine.TradingRuntime.MessageBus.Subscribe("events.*", e =>
        {
            if (e is OrderFilled && child is null)
            {
                var s = sim.Strategy;
                child = limit
                    ? s.Orders.LimitIfTouched(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(100), sim.Px(99))
                    : s.Orders.MarketIfTouched(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(99));
                s.Submit(child);
            }
        });
        Order? original = null;
        sim.Bar(60000, 100, 100, 100, 100)
            .At(90000, s => original = s.Submit(s.Orders.MarketIfTouched(sim.Id, OrderSide.Buy, sim.Qty(1), sim.Px(99.5m))))
            .Bar(120000, 100, 100.2m, 98, 99).Run();
        Assert.Equal(99.5m, sim.SingleFill(original!).LastPx.Value);
        Assert.Equal(98m, sim.SingleFill(child!).LastPx.Value);
    }

    [Theory]
    [InlineData("0.000000000000000001", "0.000000000000000001", "1")]
    [InlineData("1000000000000000", "1000000000000000", "1")]
    [InlineData("0.000000000000000001", "1", "1000000000000")]
    public void Issue3225_UnrepresentableQuoteConversionRejectsWithoutLosingOrderOrCash(string price, string step, string amount)
    {
        var tick = Price.Parse(price);
        var lot = Quantity.Parse(step);
        var cash = new Money(2000000000000m, Currencies.USDT);
        using var sim = SimHarness.For(Spot(lot, tick), new SimOptions { BypassRisk = true, StartingBalances = [cash] });
        Order? order = null;
        sim.Quote(100, tick.Value, tick.Value, lot.Value)
            .At(200, s => order = s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, Quantity.Parse(amount), quoteQuantity: true)))
            .Quote(300, tick.Value, tick.Value, lot.Value).Run();
        Assert.Equal(OrderStatus.Rejected, order!.Status);
        Assert.Empty(sim.Fills(order));
        Assert.Equal(cash.Amount, sim.Balance(Currencies.USDT));
        Assert.Empty(sim.Positions);
    }

    [Fact]
    public void Issue3010_ExplicitRemovalClearsAHiddenLevel()
    {
        using var sim = SimHarness.Spot();
        Order? order = null;
        sim.BookSnapshot(100, 100m, 102m, 5m, 2)
            .At(200, s => order = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1), sim.Px(100))));
        var moved = Scripted.BookDepth(sim.Instrument, 300, 101m, 102m, 5m, 2, replacing: true);
        var removal = Scripted.BookDepth(sim.Instrument, 350, 100m, 102m, 5m, 1);
        sim.Engine.AddData([moved with { Flags = RecordFlags.Snapshot | RecordFlags.TopOfBook },
            removal with { Deltas = [removal.Deltas[0] with { Action = BookAction.Delete }] }]);
        sim.BookSnapshot(400, 100m, 102m, 5m, 2)
            .Trade(500, 100m, 1m, AggressorSide.Seller).Run();
        Assert.Single(sim.Fills(order!));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Issue3010_HiddenDepthDoesNotImplyCanceledQueueVolume(bool bounded)
    {
        using var sim = SimHarness.Spot();
        Order? order = null;
        sim.BookSnapshot(100, 100m, 102m, 5m, 2)
            .At(200, s => order = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1), sim.Px(100))));
        var moved = Scripted.BookDepth(sim.Instrument, 300, 101m, 102m, 5m, 2, replacing: true);
        sim.Engine.AddData([moved with { Flags = RecordFlags.Snapshot | (bounded ? RecordFlags.TopOfBook : RecordFlags.None) }]);
        sim.BookSnapshot(400, 100m, 102m, 5m, 2)
            .Trade(500, 100m, 1m, AggressorSide.Seller).Run();
        Assert.Equal(bounded ? 0 : 1, sim.Fills(order!).Count);
        if (bounded) { Assert.Equal(4m, sim.Exchange.SizeAhead(order!)); }
    }
}
