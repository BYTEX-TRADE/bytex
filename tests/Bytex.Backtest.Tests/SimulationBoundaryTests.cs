using Bytex.Backtest.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;

namespace Bytex.Backtest.Tests;

public sealed class SimulationBoundaryTests
{
    private const long Day = 86_400_000;
    private static readonly LatencyModel Delay = LatencyModel.Uniform(TimeSpan.FromMilliseconds(100));

    [Fact]
    public void Issue2454_Late_alerts_and_periodic_callbacks_do_not_rewind_simulation()
    {
        using var sim = SimHarness.Perp();
        var clock = sim.Engine.Clock;
        List<long> seen = [];
        sim.Quote(100, 100, 101).At(500, _ =>
        {
            clock.SetTimeAlert("late", Scripted.Ms(200), _ => seen.Add(clock.Timestamp.Value));
            clock.SetTimer("catch-up", TimeSpan.FromMilliseconds(100), start: Scripted.Ms(200),
                stop: Scripted.Ms(600), callback: _ => seen.Add(clock.Timestamp.Value));
        }).Quote(700, 100, 101).Run();
        Assert.True(seen.Count >= 3);
        Assert.Equal(seen.OrderBy(x => x), seen);
        Assert.Equal(Scripted.Ms(500).Value, seen[0]);
        Assert.Equal(Scripted.Ms(600).Value, seen[^1]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Issue2467_Only_close_stamped_bars_at_midnight_end_the_previous_day(bool candle)
    {
        using var sim = SimHarness.Perp();
        if (candle) { sim.Bar(60_000, 100, 100, 100, 100); }
        else { sim.Quote(60_000, 100, 100); }
        sim.At(61_000, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1))));
        if (candle) { sim.Bar(Day - 60_000, 102, 102, 102, 102).Bar(Day, 102, 110, 102, 110); }
        else { sim.Quote(Day - 60_000, 102, 102).Quote(Day, 110, 110); }
        sim.Run();
        var result = sim.Engine.GetResult();
        var curve = result.EquityCurves[Currencies.USDT];
        Assert.Equal(Scripted.Ms(Day), curve[^1].Timestamp);
        Assert.True(curve[^1].Equity > curve[^2].Equity);
        Assert.Equal(candle, Assert.Single(result.Currencies).SharpeRatio == 0d);
    }

    [Fact]
    public void Issue2467_Each_midnight_close_contributes_to_the_trading_day_just_completed()
    {
        using var sim = SimHarness.Perp(new SimOptions { FeeModel = new FixedFeeModel(Money.Zero(Currencies.USDT)) });
        sim.Bar(60_000, 100, 100, 100, 100)
            .At(61_000, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1))))
            .Bar(Day, 110, 110, 110, 110)
            .Bar(Day + 60_000, 104, 104, 104, 104)
            .Bar(2 * Day, 101, 101, 101, 101).Run();
        var result = sim.Engine.GetResult();
        double gain = 10d / 100_000;
        double loss = -9d / 100_010;
        double expected = (gain + loss) / 2 * Math.Sqrt(504) / (gain - loss);
        Assert.Equal(expected, Assert.Single(result.Currencies).SharpeRatio, 7);
    }

    [Fact]
    public void Issue2683_Streaming_split_at_an_equal_timestamp_keeps_one_final_mark()
    {
        static EquityPoint[] Run(bool split)
        {
            using var sim = SimHarness.Perp();
            sim.Quote(1000, 100, 100).At(1500, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1))))
                .Quote(2000, 90, 90);
            if (split) { sim.Engine.Run(streaming: true); }
            sim.Quote(2000, 110, 110).Quote(3000, 100, 100).Run();
            return [.. sim.Engine.GetResult().EquityCurves[Currencies.USDT]];
        }
        var curve = Run(true);
        Assert.True(Assert.Single(curve, x => x.Timestamp == Scripted.Ms(2000)).Equity > curve[0].Equity);
        Assert.Equal(Run(false), curve);
    }

    [Theory]
    [InlineData(250)]
    [InlineData(500)]
    public void Issue2790_Close_waits_for_inflight_inserts_cancels_and_exit_without_restarting_strategy(long end)
    {
        using var sim = SimHarness.Perp(new SimOptions { LatencyModel = Delay });
        bool timerFired = false;
        sim.Quote(100, 99, 100).At(200, s =>
        {
            s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1)));
            s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1), sim.Px(80)));
            sim.Engine.Clock.SetTimeAlert("after-input", Scripted.Ms(end + 1), _ => timerFired = true);
        }).Quote(end, 99, 100);
        sim.Engine.Run(streaming: true);
        sim.Engine.EndWithPaperClose();
        Assert.False(timerFired);
        Assert.True(sim.Engine.ClosedAtEnd);
        Assert.Empty(sim.Engine.Cache.PositionsOpen());
        Assert.Empty(sim.Engine.Cache.OrdersOpen());
        Assert.Null(sim.Exchange.NextDueTime);
        Assert.Equal(2, sim.Events.OfType<Bytex.Core.Model.Events.OrderFilled>().Count());
    }

    [Theory]
    [InlineData(1, OrderStatus.Filled)]
    [InlineData(2, OrderStatus.Expired)]
    public void Issue3686_Day_order_uses_session_of_arrival(int day, OrderStatus expected)
    {
        using var sim = SimHarness.Spot(new SimOptions { LatencyModel = Delay });
        LimitOrder? order = null;
        sim.Quote(Day - 500, 101, 102)
            .At(Day - 50, s => order = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1), sim.Px(99), TimeInForce.Day)))
            .Quote(Day * day + 500, 97, 98).Run();
        Assert.Equal(Scripted.Ms(Day + 50), order!.TsAccepted);
        Assert.Equal(expected, order.Status);
    }

    [Fact]
    public void Issue2790_Delayed_fill_can_create_protection_which_is_cancelled_before_shutdown_completes()
    {
        using var sim = SimHarness.Perp(new SimOptions { LatencyModel = Delay });
        Order? protection = null;
        sim.Engine.TradingRuntime.MessageBus.Subscribe("events.*", e =>
        {
            if (e is Bytex.Core.Model.Events.PositionOpened)
            {
                var s = sim.Strategy;
                protection = s.Submit(s.Orders.StopMarket(sim.Id, OrderSide.Sell, sim.Qty(1), sim.Px(80), reduceOnly: true));
            }
        });
        sim.Quote(100, 99, 100).At(200, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1)))).Quote(250, 99, 100);
        sim.Engine.Run(streaming: true);
        Assert.Null(protection);
        sim.Engine.EndWithPaperClose();
        Assert.Equal(OrderStatus.Canceled, protection?.Status);
        Assert.Empty(sim.Engine.Cache.PositionsOpen());
        Assert.Empty(sim.Engine.Cache.OrdersOpen());
        Assert.Null(sim.Exchange.NextDueTime);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Issue5878_Overnight_interest_only_on_margin_exposure(bool cash)
    {
        var config = new SimOptions
        {
            Modules = [new RolloverInterestModule(TimeSpan.FromHours(22), 0.001m, 0.002m)],
        };
        using var sim = cash ? SimHarness.Spot(config) : SimHarness.Perp(config);
        sim.Quote(100, 1000, 1000).At(200, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1))))
            .Quote(Day * 2, 1000, 1000).Run();
        Assert.Single(sim.Engine.Cache.PositionsOpen());
        Assert.Equal(cash ? 0m : -2m, sim.Exchange.ModuleCharges.Sum(c => c.Amount.Amount));
    }
}
