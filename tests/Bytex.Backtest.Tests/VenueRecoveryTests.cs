using Bytex.Backtest.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;

namespace Bytex.Backtest.Tests;

public sealed class VenueRecoveryTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_published_trailing_tick_is_executable_on_touch(bool ratchet)
    {
        using SimHarness sim = SimHarness.Spot();
        Order? order = null;
        sim.Quote(1000, ratchet ? 100m : 100.1m, 100.2m)
            .At(1400, s => order = s.Submit(s.Orders.TrailingStopMarket(sim.Id, OrderSide.Sell,
                sim.Qty(1m), 100m, TrailingOffsetType.BasisPoints)))
            .Quote(2000, 100.1m, 100.2m)
            .Quote(3000, 99.1m, 99.2m).Run();

        Assert.Equal(sim.Px(99.1m), order!.TriggerPrice);
        Assert.Equal(sim.Px(99.1m), sim.SingleFill(order).LastPx);
    }

    [Fact]
    public void Restored_orders_do_not_reuse_prior_trade_or_venue_identifiers()
    {
        using SimHarness sim = SimHarness.Spot();
        Order? first = null;
        Order? second = null;
        sim.Quote(1000, 101m, 102m)
            .At(1200, s => first = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(5m), sim.Px(100m))))
            .Quote(2000, 99m, 100m, 2m)
            .At(2300, s =>
            {
                sim.Exchange.Reset();
                sim.Exchange.RestoreOrder(first!, first!.VenueOrderId!.Value);
                second = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(95m)));
            })
            .Quote(3000, 99m, 100m, 3m).Run();

        Assert.NotEqual(first!.VenueOrderId, second!.VenueOrderId);
        Assert.Equal(2, first.TradeIds.Distinct().Count());
        Assert.Equal(OrderStatus.Filled, first.Status);
    }

    [Fact]
    public void Restoring_a_partial_bid_locks_only_the_unfilled_notional_and_fees()
    {
        using SimHarness sim = SimHarness.Spot();
        Order? first = null;
        sim.Quote(1000, 101m, 102m)
            .At(1200, s => first = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(5m), sim.Px(100m))))
            .Quote(2000, 99m, 100m, 2m)
            .At(2300, _ =>
            {
                sim.Exchange.Reset();
                sim.Exchange.RestoreOrder(first!, first!.VenueOrderId!.Value);
                sim.Exchange.InitializeAccount();
            })
            .Quote(3000, 101m, 102m).Run();

        Assert.Equal(3m, first!.LeavesQuantity.Value);
        Assert.Equal(300.6m, sim.Account.BalanceLocked(Currencies.USDT)!.Value.Amount);
    }

    [Fact]
    public void Mass_status_retains_instructions_and_trailing_parameters()
    {
        using SimHarness sim = SimHarness.Spot();
        sim.Quote(1000, 100m, 101m)
            .At(1250, s =>
            {
                s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1m)));
                s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(3m), sim.Px(98m),
                    TimeInForce.Gtd, Scripted.Ms(9000), postOnly: true, displayQuantity: sim.Qty(1m)));
                s.Submit(s.Orders.TrailingStopMarket(sim.Id, OrderSide.Sell, sim.Qty(1m),
                    100m, TrailingOffsetType.Ticks, reduceOnly: true));
            })
            .Quote(2000, 100m, 101m).Run();

        var rows = sim.Exchange.GenerateMassStatus().OrderReports;
        var limit = Assert.Single(rows, r => r.OrderType == OrderType.Limit);
        Assert.True(limit.PostOnly);
        Assert.Equal(sim.Qty(1m), limit.DisplayQuantity);
        Assert.Equal(Scripted.Ms(9000), limit.ExpireTime);
        var stop = Assert.Single(rows, r => r.OrderType == OrderType.TrailingStopMarket);
        Assert.True(stop.ReduceOnly);
        Assert.Equal(100m, stop.TrailingOffset);
        Assert.Equal(TrailingOffsetType.Ticks, stop.TrailingOffsetType);
    }

    [Fact]
    public void Durable_state_restores_hedging_legs_rejects_multi_leg_capture_and_rejects_cash_positions()
    {
        SimOptions hedging = new()
        {
            OmsType = OmsType.Hedging,
            BypassRisk = true,
            FeeModel = new FixedFeeModel(Money.Zero(Currencies.USDT)),
        };
        SimulatedVenueSnapshot snapshot;
        using (SimHarness first = SimHarness.Perp(hedging))
        {
            first.Quote(1000, 50_000m, 50_000m)
                .At(1200, s => s.Submit(s.Orders.Market(first.Id, OrderSide.Buy, first.Qty(1m))))
                .Quote(2000, 50_000m, 50_000m)
                .Run();
            snapshot = first.Exchange.CaptureDurableState();
        }

        using (SimHarness restored = SimHarness.Perp(hedging))
        {
            restored.Exchange.RestoreDurableState(snapshot);
            restored.Quote(3000, 52_000m, 52_000m)
                .At(3200, s => s.Submit(s.Orders.Market(restored.Id, OrderSide.Sell, restored.Qty(1m), reduceOnly: true)))
                .Quote(4000, 52_000m, 52_000m)
                .Run();

            Assert.Equal(102_000m, restored.Balance(Currencies.USDT));
            Assert.Empty(restored.Exchange.GenerateMassStatus().PositionReports);
        }

        using (SimHarness multi = SimHarness.Perp(hedging))
        {
            multi.Quote(1000, 50_000m, 50_000m)
                .At(1200, s => s.Submit(s.Orders.Market(multi.Id, OrderSide.Buy, multi.Qty(1m))))
                .At(1300, s => s.Submit(s.Orders.Market(multi.Id, OrderSide.Sell, multi.Qty(1m))))
                .Quote(2000, 50_000m, 50_000m)
                .Run();
            Assert.Throws<NotSupportedException>(() => multi.Exchange.CaptureDurableState());
        }

        using (SimHarness cash = SimHarness.Spot())
        {
            SimulatedVenueSnapshot cashSnapshot = cash.Exchange.CaptureDurableState() with
            {
                Positions = [new SimulatedPositionSnapshot(cash.Id, 1m, 100m)],
            };
            Assert.Throws<InvalidDataException>(() => cash.Exchange.RestoreDurableState(cashSnapshot));
        }
    }
}
