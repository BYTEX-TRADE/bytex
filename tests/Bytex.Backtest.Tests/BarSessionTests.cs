using Bytex.Backtest.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;

namespace Bytex.Backtest.Tests;

public sealed class BarSessionTests
{
    [Theory]
    [InlineData(TimeInForce.AtTheOpen, false)]
    [InlineData(TimeInForce.AtTheClose, false)]
    [InlineData(TimeInForce.AtTheClose, true)]
    public void Auction_limits_ignore_regular_matching_and_execute_only_at_their_bell(TimeInForce tif, bool closeOnly)
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions { BarExecution = closeOnly ? BarExecutionMode.CloseOnly : BarExecutionMode.HighFirst });
        Order? order = null;
        sim.Quote(1000, 100m, 100.1m)
            .At(1400, s => order = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(110m), tif)))
            .Quote(1500, 99m, 99.1m)
            .Bar(3000, 105m, 108m, 98m, 103m).Run();

        var fill = sim.SingleFill(order!);
        Assert.Equal(Scripted.Ms(3000), fill.EventTime);
        Assert.Equal(tif == TimeInForce.AtTheOpen ? 105m : 103m, fill.LastPx.Value);
    }

    [Fact]
    public void Auction_amendment_never_enters_the_continuous_queue()
    {
        using SimHarness sim = SimHarness.Spot();
        Order? order = null;
        int? rank = null;
        sim.Quote(1000, 100m, 100.1m)
            .At(1300, s => order = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(90m), TimeInForce.AtTheClose)))
            .At(1400, s =>
            {
                rank = sim.Exchange.QueuePosition(order!);
                s.Modify(order!, price: sim.Px(102m));
            })
            .Bar(3000, 90m, 107m, 89m, 103m).Run();

        Assert.Null(rank);
        Assert.Empty(sim.Fills(order!));
        Assert.Equal(OrderStatus.Expired, order!.Status);
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    [InlineData(false, 1)]
    public void An_auction_expires_any_unfilled_quantity_before_the_next_trade(bool limit, int available)
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions { BarVolumeShare = 1m });
        Order? order = null;
        sim.Bar(1000, 103m, 103m, 103m, 103m)
            .At(1400, s => order = limit
                ? s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(3m), sim.Px(101m), TimeInForce.AtTheOpen))
                : s.Submit(s.Orders.MarketToLimit(sim.Id, OrderSide.Buy, sim.Qty(3m), TimeInForce.AtTheOpen)))
            .Bar(2000, 100m, 102m, 99m, 100m, available)
            .Bar(3000, 100m, 102m, 99m, 100m, 10m).Run();

        Assert.Equal(OrderStatus.Expired, order!.Status);
        Assert.Equal(Scripted.Ms(2000), order.TsClosed);
        Assert.Equal(available, order.FilledQuantity.Value);
        Assert.Equal(0, sim.Exchange.OpenOrderCount);
    }

    [Theory]
    [InlineData(false, 1650)]
    [InlineData(false, 1700)]
    [InlineData(true, 2150)]
    public void Expired_delayed_inserts_and_amendments_cannot_take_a_stale_quote(bool amend, long expiry)
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions { LatencyModel = LatencyModel.Uniform(TimeSpan.FromMilliseconds(200)) });
        Order? order = null;
        sim.Quote(1000, 100m, 100.1m)
            .At(1500, s => order = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(amend ? 98m : 101m),
                TimeInForce.Gtd, Scripted.Ms(expiry))));
        if (amend)
        {
            sim.At(1950, s => s.Modify(order!, price: sim.Px(101m)));
        }

        sim.Quote(3000, 100m, 100.1m).Run();
        Assert.Equal(OrderStatus.Expired, order!.Status);
        Assert.Equal(Scripted.Ms(amend ? 2150 : 1700), order.TsClosed);
        Assert.Empty(sim.Fills(order));
    }

    [Theory]
    [InlineData(TimeInForce.Day, true)]
    [InlineData(TimeInForce.Day, false)]
    [InlineData(TimeInForce.Gtd, true)]
    [InlineData(TimeInForce.Gtd, false)]
    public void A_bar_ending_the_session_trades_before_expiring_its_remainder(TimeInForce tif, bool reaches)
    {
        const long day = 86_400_000;
        using SimHarness sim = SimHarness.Spot();
        Order? order = null;
        var candle = Scripted.Bar(sim.Instrument, 2 * day, 100m, 105m, reaches ? 90m : 97m, 104m) with
        {
            CandleSeries = new CandleSeries(sim.Id, new SamplingRule(1, SamplingMethod.Day, PriceType.Last)),
        };
        sim.Engine.AddData([candle]);
        sim.Quote(day, 100m, 100.1m)
            .At(day + 100, s => order = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(95m),
                tif, tif == TimeInForce.Gtd ? Scripted.Ms(2 * day) : null))).Run();
        Assert.Equal(reaches ? OrderStatus.Filled : OrderStatus.Expired, order!.Status);
        Assert.Equal(Scripted.Ms(2 * day), order.TsClosed);
    }

    [Theory]
    [InlineData(true, 98.5, 99.0, LiquiditySide.Taker)]
    [InlineData(false, 99.5, 99.5, LiquiditySide.Taker)]
    [InlineData(false, 99.0, 99.0, LiquiditySide.Maker)]
    public void Triggered_limits_use_the_first_executable_price_on_a_continuous_move(
        bool stop, decimal limit, decimal price, LiquiditySide side)
    {
        using SimHarness sim = SimHarness.Spot();
        Order? order = null;
        sim.Quote(1000, 100m, 100.1m)
            .At(1400, s => order = stop
                ? s.Submit(s.Orders.StopLimit(sim.Id, OrderSide.Sell, sim.Qty(1m), sim.Px(limit), sim.Px(99m)))
                : s.Submit(s.Orders.LimitIfTouched(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(limit), sim.Px(99.5m))))
            .Bar(3000, 100m, 100.2m, 95m, 96m).Run();

        var fill = sim.SingleFill(order!);
        Assert.Equal(price, fill.LastPx.Value);
        Assert.Equal(side, fill.LiquiditySide);
    }

    [Fact]
    public void A_coarser_signal_bar_never_replays_a_low_before_entry()
    {
        using SimHarness sim = SimHarness.Spot();
        Order? order = null;
        sim.Bar(60_000, 100m, 101m, 90m, 100m)
            .Bar(120_000, 100m, 101m, 99m, 100m)
            .At(150_000, s => order = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(95m))))
            .Bar(180_000, 100m, 101m, 99m, 100m)
            .Bar(240_000, 100m, 101m, 99m, 100m)
            .Bar(300_000, 100m, 101m, 99m, 100m);
        sim.Engine.AddData([Scripted.Bar(sim.Instrument, 300_000, 100m, 101m, 90m, 100m) with
        {
            CandleSeries = new CandleSeries(sim.Id, new SamplingRule(5, SamplingMethod.Minute, PriceType.Last)),
        }]);

        sim.Run();
        Assert.Equal(OrderStatus.Accepted, order!.Status);
        Assert.Empty(sim.Fills(order));
    }

    [Theory]
    [InlineData(BarExecutionMode.HighFirst)]
    [InlineData(BarExecutionMode.LowFirst)]
    [InlineData(BarExecutionMode.OhlcPath)]
    public void A_flat_candle_provides_one_touch_to_a_resting_order(BarExecutionMode mode)
    {
        const int seed = 0;
        var rolls = new FillModel(probFillOnLimit: .5m, seed: seed);
        using SimHarness sim = SimHarness.Spot(new SimOptions { FillModel = rolls, BarExecution = mode });
        Order? order = null;
        sim.Quote(1000, 100m, 100.1m)
            .At(1400, s => order = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(99m))))
            .Bar(2000, 99m, 99m, 99m, 99m).Run();

        var reference = new FillModel(probFillOnLimit: .5m, seed: seed);
        Assert.Equal(reference.IsLimitFilled(), order!.Status == OrderStatus.Filled);
        for (int i = 0; i < 12; i++)
        {
            Assert.Equal(reference.IsLimitFilled(), rolls.IsLimitFilled());
        }
    }

    [Fact]
    public void Delayed_bracket_legs_already_past_deadline_expire_without_holds()
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions { LatencyModel = LatencyModel.Uniform(TimeSpan.FromMilliseconds(200)) });
        OrderList? bracket = null;
        sim.Quote(1000, 100m, 100.1m)
            .At(1500, s => bracket = s.SubmitList(s.Orders.BracketOrder(sim.Id, OrderSide.Buy, sim.Qty(1m),
                sim.Px(95m), sim.Px(105m), entryPrice: sim.Px(101m), entryType: OrderType.Limit,
                timeInForce: TimeInForce.Gtd, expireTime: Scripted.Ms(1650))))
            .Quote(3000, 108m, 109m).Run();

        Assert.All(bracket!.Orders, o => Assert.Equal(OrderStatus.Expired, o.Status));
        Assert.Empty(sim.Exchange.GenerateMassStatus().OrderReports);
        Assert.Empty(sim.Positions);
    }

    [Theory]
    [InlineData(OrderType.Limit, TimeInForce.AtTheOpen)]
    [InlineData(OrderType.Limit, TimeInForce.AtTheClose)]
    [InlineData(OrderType.StopLimit, TimeInForce.AtTheOpen)]
    [InlineData(OrderType.LimitIfTouched, TimeInForce.AtTheClose)]
    [InlineData(OrderType.TrailingStopLimit, TimeInForce.AtTheClose)]
    public void Post_only_auction_orders_are_rejected_and_never_fill_as_taker(OrderType type, TimeInForce tif)
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions
        {
            BypassRisk = true,
            StartingBalances = [new Money(105m, Currencies.USDT)],
            FeeModel = new RateFeeModel(0m, 0.1m),
        });
        Order? order = null;
        decimal bellPrice = type == OrderType.LimitIfTouched ? 98m : 105m;
        sim.Quote(1000, 99m, 100m)
            .At(1400, s => order = type switch
            {
                OrderType.Limit => s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(105m), tif, postOnly: true)),
                OrderType.StopLimit => s.Submit(s.Orders.StopLimit(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(105m), sim.Px(102m), timeInForce: tif, postOnly: true)),
                OrderType.LimitIfTouched => s.Submit(s.Orders.LimitIfTouched(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(105m), sim.Px(99m), timeInForce: tif, postOnly: true)),
                OrderType.TrailingStopLimit => s.Submit(s.Orders.TrailingStopLimit(sim.Id, OrderSide.Buy, sim.Qty(1m), 2m, 3m, TrailingOffsetType.Price, sim.Px(105m), sim.Px(102m), timeInForce: tif, postOnly: true)),
                _ => throw new ArgumentOutOfRangeException(nameof(type)),
            })
            .Bar(3000, bellPrice, 106m, 97m, bellPrice).Run();

        Assert.Equal(OrderStatus.Rejected, order!.Status);
        Assert.Empty(sim.Fills(order));
        Assert.Equal(105m, sim.Balance(Currencies.USDT));
    }

    [Fact]
    public void Released_post_only_auction_oto_child_is_canceled_instead_of_filling_as_taker()
    {
        using SimHarness sim = SimHarness.Perp();
        Order? child = null;
        sim.Quote(1000, 100m, 100m)
            .At(1400, s =>
            {
                OrderListId listId = new("OL-AUCTION-1");
                ClientOrderId entryId = new("O-AUCTION-ENTRY-1");
                ClientOrderId exitId = new("O-AUCTION-EXIT-1");
                Order entry = MarketOrder.Create(new OrderParams
                {
                    ModuleHostId = s.ModuleHostId,
                    StrategyId = s.StrategyId,
                    MarketKey = sim.Id,
                    ClientOrderId = entryId,
                    Side = OrderSide.Buy,
                    Quantity = sim.Qty(1m),
                    Contingency = ContingencyType.Oto,
                    OrderListId = listId,
                    LinkedOrderIds = [exitId],
                    InitId = Guid.NewGuid(),
                    CreatedTime = sim.Engine.Clock.Timestamp,
                });
                child = LimitOrder.Create(new OrderParams
                {
                    ModuleHostId = s.ModuleHostId,
                    StrategyId = s.StrategyId,
                    MarketKey = sim.Id,
                    ClientOrderId = exitId,
                    Side = OrderSide.Sell,
                    Quantity = sim.Qty(1m),
                    TimeInForce = TimeInForce.AtTheClose,
                    PostOnly = true,
                    ReduceOnly = true,
                    ParentOrderId = entryId,
                    OrderListId = listId,
                    InitId = Guid.NewGuid(),
                    CreatedTime = sim.Engine.Clock.Timestamp,
                }, sim.Px(99m));
                s.SubmitList(new OrderList(listId, [entry, child]));
            })
            .Bar(3000, 100m, 102m, 98m, 100m).Run();

        Assert.Equal(OrderStatus.Canceled, child!.Status);
        Assert.Empty(sim.Fills(child));
    }
}
