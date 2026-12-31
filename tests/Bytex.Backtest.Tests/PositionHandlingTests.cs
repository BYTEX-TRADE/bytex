using Bytex.Backtest.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;

namespace Bytex.Backtest.Tests;

// Why: the venue's OMS type decides how fills become positions. Netting keeps one position per instrument and
// strategy (a larger opposite fill closes it and opens a new one); hedging opens a position per entry order.
public sealed class PositionHandlingTests
{
    private static SimOptions ZeroFees(OmsType oms) => new() { OmsType = oms, FeeModel = new FixedFeeModel(Money.Zero(Currencies.USDT)) };

    [Fact]
    public void Netting_adds_same_side_fills_to_one_position_at_the_volume_weighted_entry_price()
    {
        using SimHarness sim = SimHarness.Perp(ZeroFees(OmsType.Netting));
        sim.Quote(1000, 50_000.0m, 50_000.0m)
            .At(1100, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1m))))
            .Quote(2000, 53_000.0m, 53_000.0m)
            .At(2100, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(2m))))
            .Quote(3000, 53_000.0m, 53_000.0m)
            .Run();

        Position position = Assert.Single(sim.Positions);
        Assert.Equal("bx-market:v2/SIM/BTCUSDT-PERP-Scripted-001", position.Id.Value);
        Assert.Equal(PositionSide.Long, position.Side);
        Assert.Equal(sim.Qty(3m), position.Quantity);
        Assert.Equal(52_000m, position.AvgPxOpen); // (50 000 + 2 * 53 000) / 3
        Assert.Equal(["PositionOpened", "PositionChanged"], sim.Events.OfType<PositionEvent>().Select(e => e.GetType().Name));
    }

    [Fact]
    public void Netting_closes_the_position_when_an_opposite_fill_matches_its_size_and_numbers_the_next_one()
    {
        using SimHarness sim = SimHarness.Perp(ZeroFees(OmsType.Netting));
        sim.Quote(1000, 50_000.0m, 50_000.0m)
            .At(1100, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1m))))
            .At(1200, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Sell, sim.Qty(1m))))
            .At(1300, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Sell, sim.Qty(1m))))
            .Quote(2000, 50_000.0m, 50_000.0m)
            .Run();

        Assert.Equal(2, sim.Positions.Count);
        Position first = sim.Positions.Single(p => p.Id.Value == "bx-market:v2/SIM/BTCUSDT-PERP-Scripted-001");
        Position second = sim.Positions.Single(p => p.Id.Value == "bx-market:v2/SIM/BTCUSDT-PERP-Scripted-001-2");
        Assert.True(first.IsClosed);
        Assert.Equal(PositionSide.Long, first.EntrySide);
        Assert.Equal(Scripted.Ms(1200), first.TsClosed);
        Assert.Equal(PositionSide.Short, second.Side);
        Assert.Equal(sim.Qty(1m), second.Quantity);
    }

    [Fact]
    public void Netting_splits_a_flipping_fill_into_a_closing_part_and_an_opening_part()
    {
        // Long 1 @ 50 000, then sell 3 @ 51 000 with a 0.05 % taker fee (76.5 in total).
        using SimHarness sim = SimHarness.Perp(new SimOptions { OmsType = OmsType.Netting });
        MarketOrder? flip = null;
        sim.Quote(1000, 50_000.0m, 50_000.0m)
            .At(1100, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1m))))
            .Quote(2000, 51_000.0m, 51_000.0m)
            .At(2100, s => flip = s.Submit(s.Orders.Market(sim.Id, OrderSide.Sell, sim.Qty(3m))))
            .Quote(3000, 51_000.0m, 51_000.0m)
            .Run();

        List<OrderFilled> fills = sim.Fills(flip!).ToList();
        Assert.Equal(["T-2-C", "T-2-O"], fills.Select(f => f.TradeId.Value));
        Assert.Equal([sim.Qty(1m), sim.Qty(2m)], fills.Select(f => f.LastQty));
        Assert.Equal([new Money(25.5m, Currencies.USDT), new Money(51m, Currencies.USDT)], fills.Select(f => f.Commission)); // 76.5 split 1:2
        Assert.Equal(OrderStatus.Filled, flip!.Status);
        Assert.Equal(sim.Qty(3m), flip.FilledQuantity);

        Position closed = sim.Positions.Single(p => p.IsClosed);
        Position opened = sim.Positions.Single(p => p.IsOpen);
        Assert.Equal(new Money(1000m - 25m - 25.5m, Currencies.USDT), closed.RealizedPnl);
        Assert.Equal(PositionSide.Short, opened.Side);
        Assert.Equal(sim.Qty(2m), opened.Quantity);
        Assert.Equal(51_000m, opened.AvgPxOpen);
        Assert.Equal(new Money(-51m, Currencies.USDT), opened.RealizedPnl);
        Assert.Equal(
            ["PositionOpened", "PositionClosed", "PositionOpened"],
            sim.Events.OfType<PositionEvent>().Select(e => e.GetType().Name));
    }

    [Fact]
    public void Hedging_opens_a_separate_position_for_every_entry_order_even_in_opposite_directions()
    {
        using SimHarness sim = SimHarness.Perp(ZeroFees(OmsType.Hedging));
        sim.Quote(1000, 50_000.0m, 50_000.0m)
            .At(1100, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1m))))
            .At(1200, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Sell, sim.Qty(2m))))
            .Quote(2000, 50_000.0m, 50_000.0m)
            .Run();

        Assert.Equal(2, sim.Positions.Count);
        Assert.All(sim.Positions, p => Assert.True(p.IsOpen));
        Assert.Equal(sim.Qty(1m), sim.Positions.Single(p => p.IsLong).Quantity);
        Assert.Equal(sim.Qty(2m), sim.Positions.Single(p => p.IsShort).Quantity);
        Assert.Equal(-1m, sim.Engine.TradingRuntime.Portfolio.NetPosition(sim.Id));
    }

    // The position an order was submitted against has to survive until the fill is applied, or a closing order opens
    // a new opposite position and the book grows a leg nobody asked for.
    [Fact]
    public void Hedging_order_submitted_against_a_position_id_reduces_that_position_only()
    {
        using SimHarness sim = SimHarness.Perp(ZeroFees(OmsType.Hedging));
        sim.Quote(1000, 50_000.0m, 50_000.0m)
            .At(1100, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(2m))))
            .At(1200, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(5m))))
            .Quote(2000, 52_000.0m, 52_000.0m)
            .At(2100, s =>
            {
                Position smaller = s.Store.PositionsOpen().Single(p => p.Quantity == sim.Qty(2m));
                s.Submit(s.Orders.Market(sim.Id, OrderSide.Sell, sim.Qty(2m)), smaller.Id);
            })
            .Quote(3000, 52_000.0m, 52_000.0m)
            .Run();

        Assert.Equal(2, sim.Positions.Count);
        Position closed = sim.Positions.Single(p => p.IsClosed);
        Position open = sim.Positions.Single(p => p.IsOpen);
        Assert.Equal(sim.Qty(2m), closed.PeakQuantity);
        Assert.Equal(new Money(4000m, Currencies.USDT), closed.RealizedPnl); // (52 000 - 50 000) * 2
        Assert.Equal(sim.Qty(5m), open.Quantity);
    }

    // The venue's own book is netted whatever the account does, so a long leg and a short leg net to nothing: judged
    // against that net, the close of either leg would be refused as an order that increases a position.
    [Fact]
    public void Hedging_close_position_helper_closes_one_leg_of_a_fully_hedged_book()
    {
        using SimHarness sim = SimHarness.Perp(ZeroFees(OmsType.Hedging));
        sim.Quote(1000, 50_000.0m, 50_000.0m)
            .At(1100, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1m))))
            .At(1200, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Sell, sim.Qty(1m))))
            .At(1300, s => s.Close(s.Store.PositionsOpen().Single(p => p.IsLong)))
            .Quote(2000, 50_000.0m, 50_000.0m)
            .Run();

        Assert.True(sim.Positions.Single(p => p.EntrySide == PositionSide.Long).IsClosed);
        Assert.True(sim.Positions.Single(p => p.EntrySide == PositionSide.Short).IsOpen);
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(false, 2)]
    [InlineData(true, 1)]
    public void A_resting_reduce_only_exit_cannot_reverse_its_named_hedge_after_a_scale_out(bool fillOrKill, int sold)
    {
        using SimHarness sim = SimHarness.Perp(ZeroFees(OmsType.Hedging));
        Order? exit = null;
        Position? target = null;
        sim.Quote(1000, 100m, 100.1m)
            .At(1100, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(2m))))
            .At(1200, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Sell, sim.Qty(3m))))
            .At(1300, s =>
            {
                target = s.Store.PositionsOpen().Single(p => p.IsLong);
                exit = s.Submit(s.Orders.StopLimit(sim.Id, OrderSide.Sell, sim.Qty(2m), sim.Px(97m), sim.Px(99m),
                    timeInForce: fillOrKill ? TimeInForce.Fok : TimeInForce.Gtc, reduceOnly: true), target.Id);
            })
            .At(1400, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Sell, sim.Qty(sold), reduceOnly: true), target!.Id));
        if (fillOrKill)
        {
            sim.BookDepth(2000, 98m, 98.1m, size: 1m, levels: 3);
        }
        else
        {
            sim.Quote(2000, 98m, 98.1m);
        }

        sim.Run();

        Assert.Equal(fillOrKill ? 0m : 2m - sold, exit!.FilledQuantity.Value);
        Assert.Equal(OrderStatus.Canceled, exit.Status);
        Assert.Equal(fillOrKill ? 1m : 0m, target!.SignedQuantity);
        Assert.Equal(-3m, Assert.Single(sim.Positions, p => p.IsShort).SignedQuantity);
        Assert.Equal(target.SignedQuantity - 3m, sim.Exchange.NetPosition(sim.Id));
        Assert.Equal(0, sim.Exchange.OpenOrderCount);
    }

    [Theory]
    [InlineData(3, 1)]
    [InlineData(1, 2)]
    public void A_bracket_stop_without_an_explicit_id_is_capped_by_its_entry_leg(int levelSize, int fills)
    {
        using SimHarness sim = SimHarness.Perp(ZeroFees(OmsType.Hedging));
        OrderList? bracket = null;
        sim.Quote(1000, 100m, 100.1m)
            .At(1100, s => bracket = s.SubmitList(s.Orders.BracketOrder(sim.Id, OrderSide.Sell, sim.Qty(3m),
                sim.Px(101m), sim.Px(95m))))
            .At(1200, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1m), reduceOnly: true),
                bracket!.Orders[0].PositionId))
            .BookDepth(2000, 101.9m, 102m, size: levelSize, levels: 3)
            .Run();

        Order stop = bracket!.Orders[1];
        Assert.Single(stop.Events.OfType<OrderAccepted>());
        Assert.Equal(2m, stop.FilledQuantity.Value);
        Assert.Equal(fills, sim.Fills(stop).Count);
        Assert.Equal(bracket.Orders[0].PositionId, stop.PositionId);
        Assert.Equal(OrderStatus.Canceled, stop.Status);
        Assert.True(Assert.Single(sim.Positions).IsClosed);
        Assert.Equal(0m, sim.Exchange.NetPosition(sim.Id));
        Assert.Equal(0, sim.Exchange.OpenOrderCount);
    }

    [Fact]
    public void A_protective_stop_can_arrive_before_its_cached_hedge_is_restored()
    {
        using SimHarness sim = SimHarness.Perp(ZeroFees(OmsType.Hedging));
        PositionId id = new("restored-leg");
        Order? stop = null;
        sim.Quote(1000, 100m, 100.1m)
            .At(1100, s =>
            {
                sim.Exchange.RestorePosition(sim.Id, 1m, 100m);
                stop = s.Submit(s.Orders.StopMarket(sim.Id, OrderSide.Sell, sim.Qty(2m), sim.Px(99m), reduceOnly: true), id);
            })
            .At(1200, s =>
            {
                OrderFilled opening = new(s.ModuleHostId, s.StrategyId, sim.Id, new ClientOrderId("entry"),
                    new VenueOrderId("open"), sim.Exchange.AccountId, new TradeId("prior"), id,
                    OrderSide.Buy, OrderType.Market, sim.Qty(1m), sim.Px(100m), Currencies.USDT,
                    Money.Zero(Currencies.USDT), LiquiditySide.Taker, Guid.NewGuid(), Scripted.Ms(900), s.Now);
                sim.Engine.Cache.AddPosition(new Position(sim.Instrument, opening));
            })
            .Quote(2000, 98m, 98.1m)
            .Run();

        Assert.Single(stop!.Events.OfType<OrderAccepted>());
        Assert.Equal(id, stop.PositionId);
        Assert.Equal(1m, sim.SingleFill(stop).LastQty.Value);
        Assert.Equal(OrderStatus.Canceled, stop.Status);
        Assert.True(Assert.Single(sim.Positions).IsClosed);
        Assert.Equal(0m, sim.Exchange.NetPosition(sim.Id));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_unresolved_hedge_stop_can_rest_but_cannot_open_a_position(bool named)
    {
        using SimHarness sim = SimHarness.Perp(ZeroFees(OmsType.Hedging));
        Order? stop = null;
        OrderStatus? resting = null;
        sim.Quote(1000, 100m, 100.1m)
            .At(1100, s => stop = s.Submit(s.Orders.StopMarket(sim.Id, OrderSide.Sell, sim.Qty(1m), sim.Px(99m),
                reduceOnly: true), named ? new PositionId("unavailable") : null))
            .At(1200, _ => resting = stop!.Status)
            .Quote(2000, 98m, 98.1m)
            .Run();

        Assert.Equal(OrderStatus.Accepted, resting);
        Assert.Equal(OrderStatus.Canceled, stop!.Status);
        Assert.Empty(sim.Fills(stop));
        Assert.Empty(sim.Positions);
        Assert.Equal(0m, sim.Exchange.NetPosition(sim.Id));
        Assert.Equal(0, sim.Exchange.OpenOrderCount);
    }

    [Fact]
    public void Close_all_positions_flattens_a_netting_position_with_a_reduce_only_market_order()
    {
        using SimHarness sim = SimHarness.Perp(ZeroFees(OmsType.Netting));
        sim.Quote(1000, 50_000.0m, 50_000.0m)
            .At(1100, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Sell, sim.Qty(2m))))
            .Quote(2000, 49_000.0m, 49_000.0m)
            .At(2100, s => s.CloseAll(sim.Id))
            .Quote(3000, 49_000.0m, 49_000.0m)
            .Run();

        Position position = Assert.Single(sim.Positions);
        Assert.True(position.IsClosed);
        Assert.Equal(new Money(2000m, Currencies.USDT), position.RealizedPnl);
        Order closing = sim.Engine.Cache.Orders().Single(o => o.IsReduceOnly);
        Assert.Equal(OrderSide.Buy, closing.Side);
        Assert.Equal(sim.Qty(2m), closing.Quantity);
        Assert.Equal(102_000m, sim.Balance(Currencies.USDT));
    }
}
