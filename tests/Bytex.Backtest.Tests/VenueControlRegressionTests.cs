using Bytex.Backtest.Tests.Support;
using Bytex.Core.Engines;
using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;

namespace Bytex.Backtest.Tests;

public sealed class VenueControlRegressionTests
{
    private static SimHarness Paced()
    {
        SimHarness sim = SimHarness.Perp();
        sim.Engine.AddOrderSchedule(new TwapSchedule(new TwapScheduleConfig
        {
            Horizon = TimeSpan.FromSeconds(4), Interval = TimeSpan.FromSeconds(1),
        }));
        return sim;
    }

    [Fact]
    public void Issue6000_DayMarketSlicesKeepTheParentLifetime()
    {
        using var sim = Paced();
        sim.Quote(1000, 100m, 100m)
            .At(1400, strategy => strategy.Submit(strategy.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(4m),
                timeInForce: TimeInForce.Day, orderScheduleId: TwapSchedule.DefaultOrderScheduleId)))
            .Quote(6000, 100m, 100m).Run();
        var slices = sim.Engine.Cache.Orders().Where(order => order.IsSpawned).ToList();
        Assert.NotEmpty(slices);
        Assert.All(slices, order => Assert.Equal(TimeInForce.Day, order.TimeInForce));
    }

    [Fact]
    public void Issue5900_CancellingParentAlsoCancelsRestingSlice()
    {
        using var sim = Paced();
        Order? parent = null;
        sim.Quote(1000, 100m, 100m)
            .At(1200, strategy =>
            {
                parent = strategy.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(4m), sim.Px(90m),
                    orderScheduleId: TwapSchedule.DefaultOrderScheduleId);
                strategy.Submit(parent);
            })
            .At(1300, strategy => strategy.Cancel(parent!))
            .Quote(2500, 88m, 89m)
            .Quote(6000, 88m, 89m).Run();
        var child = Assert.Single(sim.Engine.Cache.OrdersForExecSpawn(parent!.ClientOrderId));
        Assert.Equal(OrderStatus.Canceled, child.Status);
        Assert.Empty(sim.Fills(child));
    }

    [Fact]
    public void Issue4037_GeneratedSliceSkipsPreviouslyUsedChildId()
    {
        using var sim = Paced();
        Order? existing = null;
        Order? parent = null;
        sim.Quote(1000, 100m, 100m)
            .At(1200, strategy =>
            {
                parent = strategy.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(4m), orderScheduleId: TwapSchedule.DefaultOrderScheduleId);
                existing = strategy.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(.001m), sim.Px(50m),
                    clientOrderId: new ClientOrderId(parent.ClientOrderId.Value + "-E1"));
                sim.Engine.Cache.AddOrder(existing);
                strategy.Submit(parent);
            })
            .Quote(2000, 100m, 100m)
            .Quote(6500, 100m, 100m).Run();
        Assert.Same(existing, sim.Engine.Cache.Order(existing!.ClientOrderId));
        Assert.Equal(OrderStatus.Initialized, existing.Status);
        Assert.Equal(4m, sim.Engine.Cache.OrdersForExecSpawn(parent!.ClientOrderId).Sum(slice => slice.Quantity.Value));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Retrying_flatten_reuses_a_working_partial_close_but_replaces_a_canceled_one(bool cancel)
    {
        using var sim = SimHarness.Perp(new SimOptions
        {
            AccountType = AccountType.Margin, OmsType = OmsType.Hedging, BarVolumeShare = .1m,
        });
        decimal? remaining = null;
        sim.Quote(1000, 50000m, 50000m)
            .At(1100, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1m))))
            .Bar(2000, 50000m, 50000m, 50000m, 50000m, 4m)
            .At(2100, s => PaperShutdown.Flatten(s, sim.Engine.TradingRuntime, false, true))
            .At(2200, s =>
            {
                var close = sim.Engine.Cache.OrdersOpen().Single();
                remaining = close.LeavesQuantity.Value;
                if (cancel) { s.Cancel(close); }
                PaperShutdown.Flatten(s, sim.Engine.TradingRuntime, false, true);
            })
            .Bar(3000, 50000m, 50000m, 50000m, 50000m, 20m).Run();

        Assert.Equal(.6m, remaining);
        var closes = sim.Engine.Cache.Orders().Where(o => o.Tags?.Contains("SHUTDOWN") == true).ToList();
        Assert.Equal(1m, closes.Sum(o => o.FilledQuantity.Value));
        Assert.Equal(cancel ? 2 : 1, closes.Count);
        Assert.Equal(0m, sim.Exchange.NetPosition(sim.Id));
        Assert.True(Assert.Single(sim.Positions).IsClosed);
    }

    [Fact]
    public void Retrying_flatten_before_the_close_acknowledgment_sends_one_reduction()
    {
        using var sim = SimHarness.Perp(new SimOptions
        {
            AccountType = AccountType.Margin, OmsType = OmsType.Hedging,
            LatencyModel = LatencyModel.Uniform(TimeSpan.FromMilliseconds(500)),
        });
        sim.Quote(1000, 50000m, 50000m)
            .At(1100, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1m))))
            .At(1800, s => PaperShutdown.Flatten(s, sim.Engine.TradingRuntime, false, true))
            .At(1900, s => PaperShutdown.Flatten(s, sim.Engine.TradingRuntime, false, true))
            .Quote(3000, 50000m, 50000m).Run();

        Assert.Equal(0m, sim.Exchange.NetPosition(sim.Id));
        Assert.Single(sim.Engine.Cache.Orders(), o => o.Tags?.Contains("SHUTDOWN") == true);
        Assert.True(Assert.Single(sim.Positions).IsClosed);
    }

    [Fact]
    public void Retrying_flatten_waits_for_a_delayed_cancel_then_closes_only_the_remainder()
    {
        using var sim = SimHarness.Perp(new SimOptions
        {
            AccountType = AccountType.Margin, OmsType = OmsType.Hedging, BarVolumeShare = .1m,
            LatencyModel = LatencyModel.Uniform(TimeSpan.FromMilliseconds(500)),
        });
        var runtime = sim.Engine.TradingRuntime;
        Order[] Closes() => sim.Engine.Cache.Orders().Where(o => o.Tags.Contains("SHUTDOWN")).ToArray();
        sim.Quote(1000, 50000m, 50000m)
            .At(1100, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1m))))
            .Bar(1700, 50000m, 50000m, 50000m, 50000m, 4m)
            .At(1800, s => PaperShutdown.Flatten(s, runtime, false, true))
            .At(1900, s =>
            {
                var close = Assert.Single(Closes());
                s.Cancel(close);
                Assert.True(close.Status == OrderStatus.PendingCancel || runtime.Cache.IsOrderPendingCancelLocal(close.ClientOrderId));
                PaperShutdown.Flatten(s, runtime, false, true);
                Assert.Single(Closes());
            })
            .At(2600, s =>
            {
                var original = Assert.Single(Closes());
                Assert.Equal(OrderStatus.Canceled, original.Status);
                Assert.Equal(.4m, original.FilledQuantity.Value);
                PaperShutdown.Flatten(s, runtime, false, true);
                Assert.Equal(.6m, Assert.Single(Closes(), o => o != original).Quantity.Value);
            })
            .Bar(3200, 50000m, 50000m, 50000m, 50000m, 20m).Run();

        Assert.Equal(1m, Closes().Sum(o => o.FilledQuantity.Value));
        Assert.Equal(0m, sim.Exchange.NetPosition(sim.Id));
        Assert.True(Assert.Single(sim.Positions).IsClosed);
    }

    [Fact]
    public void Issue5896_FlattenStopsPacingBetweenFilledSlices()
    {
        using var sim = Paced();
        Order? parent = null;
        sim.Quote(1000, 100m, 100m)
            .At(1200, strategy =>
            {
                parent = strategy.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(4m), orderScheduleId: TwapSchedule.DefaultOrderScheduleId);
                strategy.Submit(parent);
            })
            .At(1400, strategy => PaperShutdown.Flatten(strategy, sim.Engine.TradingRuntime, true, true))
            .Quote(2700, 100m, 100m)
            .Quote(6500, 100m, 100m).Run();
        Assert.Single(sim.Engine.Cache.OrdersForExecSpawn(parent!.ClientOrderId));
        Assert.Equal(0m, sim.Engine.TradingRuntime.Portfolio.NetPosition(sim.Id));
    }

    [Fact]
    public void Issue5914_EntryFillCallbackCanSellTheNewCashInventory()
    {
        using var sim = SimHarness.Spot(new SimOptions { StartingBalances = [new Money(1_000m, Currencies.USDT)], FeeModel = new FixedFeeModel(Money.Zero(Currencies.USDT)) });
        Order? entry = null;
        Order? exit = null;
        sim.Engine.TradingRuntime.MessageBus.Subscribe("events.*", item =>
        {
            if (item is OrderFilled fill && fill.ClientOrderId == entry?.ClientOrderId && exit is null)
            {
                exit = sim.Strategy.Orders.Market(sim.Id, OrderSide.Sell, sim.Qty(1m));
                sim.Strategy.Submit(exit);
            }
        });
        sim.Quote(1000, 100m, 100m)
            .At(1200, strategy =>
            {
                entry = strategy.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1m));
                strategy.Submit(entry);
            })
            .Quote(2000, 100m, 100m).Run();
        Assert.NotNull(exit);
        Assert.Equal(OrderStatus.Filled, exit.Status);
        Assert.Equal(0m, sim.Engine.TradingRuntime.Portfolio.NetPosition(sim.Id));
    }

    [Fact]
    public void Issue3400_MarginAdmissionCountsUnrealizedLoss()
    {
        using var sim = SimHarness.Perp(new SimOptions
        {
            StartingBalances = [new Money(1_000m, Currencies.USDT)], DefaultLeverage = 10m,
            Liquidate = false, BypassRisk = true, FeeModel = new FixedFeeModel(Money.Zero(Currencies.USDT)),
        });
        Order? extra = null;
        sim.Quote(1000, 100m, 100m, size: 100m)
            .At(1100, strategy => strategy.Submit(strategy.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(50m))))
            .Quote(2000, 92m, 92m, size: 100m)
            .At(2100, strategy =>
            {
                Assert.Equal(50m, sim.Engine.TradingRuntime.Portfolio.NetPosition(sim.Id));
                extra = strategy.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(30m));
                strategy.Submit(extra);
            })
            .Quote(3000, 92m, 92m).Run();
        Assert.NotNull(extra);
        Assert.Equal(OrderStatus.Rejected, extra.Status);
        Assert.Equal(50m, sim.Engine.TradingRuntime.Portfolio.NetPosition(sim.Id));
    }

    [Fact]
    public void Issue5012_VenueLiquidationCannotBeWithdrawnByAClientCancelAll()
    {
        using var sim = SimHarness.Perp(new SimOptions { StartingBalances = [new Money(2_600m, Currencies.USDT)],
            DefaultLeverage = 20m, FeeModel = new FixedFeeModel(Money.Zero(Currencies.USDT)) });
        sim.Quote(1000, 50_000m, 50_000m)
            .At(1100, strategy => strategy.Submit(strategy.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1m))))
            .Bar(2000, 47_400m, 47_400m, 47_400m, 47_400m, 5m)
            .At(2100, strategy => strategy.CancelAll(sim.Id))
            .Bar(3000, 47_400m, 47_400m, 47_400m, 47_400m, 9m).Run();
        var forced = Assert.Single(sim.Engine.Cache.Orders(), order => order.Tags?.Contains(SimulatedExchange.LiquidationTag) == true);
        Assert.Equal(OrderStatus.Filled, forced.Status);
        Assert.True(Assert.Single(sim.Positions).IsClosed);
    }

    [Fact]
    public void Issue6029_BracketSiblingIsIneligibleDuringWinnerFillCallback()
    {
        using var sim = SimHarness.Spot();
        OrderList? bracket = null;
        sim.Engine.TradingRuntime.MessageBus.Subscribe("events.*", item =>
        {
            if (item is OrderFilled fill && bracket is { } orders && fill.ClientOrderId == orders.Orders[2].ClientOrderId)
            {
                sim.Strategy.Modify(orders.Orders[1], triggerPrice: sim.Px(120m));
            }
        });
        sim.Quote(1000, 99m, 100m)
            .At(1200, strategy =>
            {
                bracket = strategy.Orders.BracketOrder(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(90m), sim.Px(110m));
                strategy.SubmitList(bracket);
            })
            .Quote(2100, 111m, 112m)
            .Quote(2500, 85m, 86m).Run();
        Assert.NotNull(bracket);
        Assert.Equal(OrderStatus.Filled, bracket.Orders[2].Status);
        Assert.Equal(OrderStatus.Canceled, bracket.Orders[1].Status);
        Assert.Empty(sim.Fills(bracket.Orders[1]));
        Assert.Empty(bracket.Orders[1].Events.OfType<OrderUpdated>());
    }

    [Fact]
    public void Issue5922_OperatorCloseRemainsAvailableWithNormalSubmissionBudgetExhausted()
    {
        using var sim = SimHarness.Spot();
        sim.Quote(1000, 100m, 100m)
            .At(1100, strategy =>
            {
                strategy.Submit(strategy.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1m)));
                int limit = sim.Engine.TradingRuntime.OrderPolicy.Config.MaxOrderSubmitRate;
                for (int i = 1; i < limit; i++)
                {
                    strategy.Submit(strategy.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(.001m), sim.Px(50m)));
                }

                PaperShutdown.Flatten(strategy, sim.Engine.TradingRuntime, false, true);
            })
            .Quote(2100, 100m, 100m).Run();
        var close = Assert.Single(sim.Engine.Cache.Orders(), o => o.Tags?.Contains("SHUTDOWN") == true);
        Assert.Equal(OrderStatus.Filled, close.Status);
        Assert.True(Assert.Single(sim.Positions).IsClosed);
    }

    [Fact]
    public void Issue4225_RestoredEntryLinksDoNotCancelProtectiveChildren()
    {
        using var sim = SimHarness.Perp();
        OrderList? bracket = null;
        sim.Quote(1000, 100m, 101m)
            .At(1100, strategy =>
            {
                bracket = strategy.Orders.BracketOrder(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(87m), sim.Px(120m),
                    entryPrice: sim.Px(95m), entryType: OrderType.Limit);
                strategy.SubmitList(bracket);
            })
            .At(1300, _ =>
            {
                sim.Exchange.Reset();
                foreach (Order order in bracket!.Orders)
                {
                    sim.Exchange.RestoreOrder(order, order.VenueOrderId!.Value, order.LinkedOrderIds);
                }
            })
            .Quote(2100, 94m, 95m)
            .Quote(2600, 99m, 100m).Run();
        Assert.NotNull(bracket);
        Assert.Equal(OrderStatus.Filled, bracket.Orders[0].Status);
        Assert.All(bracket.Orders.Skip(1), exit => Assert.True(exit.IsOpen));
    }
}
