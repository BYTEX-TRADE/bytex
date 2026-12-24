using Bytex.Backtest.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;

namespace Bytex.Backtest.Tests;

// Why: an emulated order leaves for the venue as a market or limit order in the held order's place. The report's exit
// reason says why a position ended, so a stop that ended it is a stop whoever was holding it, and a run that asks the
// engine to hold its stops must not lose every "stop" from its report.
public sealed class EmulatedExitReasonTests
{
    private static SimOptions Venue => new()
    {
        AccountType = AccountType.Margin,
        StartingBalances = [new Money(100_000m, Currencies.USDT)],
        FeeModel = new FixedFeeModel(Money.Zero(Currencies.USDT)),
    };

    private static string? ExitReason(Func<ScriptedStrategy, SimHarness, TriggerType, Order> exit, TriggerType trigger, params decimal[] prices)
    {
        using SimHarness sim = SimHarness.For(TestInstruments.Perp(), Venue);
        sim.Quote(1000, 50_000.0m, 50_000.0m)
            .At(1500, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1m))))
            .Quote(2000, 50_000.0m, 50_000.0m)
            .At(2500, s => s.Submit(exit(s, sim, trigger)));
        for (int i = 0; i < prices.Length; i++)
        {
            sim.Quote(3000 + (i * 1000), prices[i], prices[i]);
        }

        sim.Run();
        PositionReportRow row = Assert.Single(sim.Engine.GetResult().Positions);
        Assert.Equal(PositionSide.Flat, row.Side);
        return row.ExitReason;
    }

    [Theory]
    [InlineData(TriggerType.Default)]
    [InlineData(TriggerType.BidAsk)]
    public void A_stop_market_exit_is_reported_as_a_stop(TriggerType trigger)
        => Assert.Equal("stop", ExitReason(
            (s, sim, t) => s.Orders.StopMarket(sim.Id, OrderSide.Sell, sim.Qty(1m), sim.Px(49_000m), reduceOnly: true, emulationTrigger: t),
            trigger, 49_000m, 49_000m));

    [Theory]
    [InlineData(TriggerType.Default)]
    [InlineData(TriggerType.BidAsk)]
    public void A_stop_limit_exit_is_reported_as_a_stop(TriggerType trigger)
        => Assert.Equal("stop", ExitReason(
            (s, sim, t) => s.Orders.StopLimit(sim.Id, OrderSide.Sell, sim.Qty(1m), sim.Px(48_900m), sim.Px(49_000m), reduceOnly: true, emulationTrigger: t),
            trigger, 49_000m, 49_000m));

    [Theory]
    [InlineData(TriggerType.Default)]
    [InlineData(TriggerType.BidAsk)]
    public void A_market_order_exit_is_still_reported_as_a_market_order(TriggerType trigger)
        => Assert.Equal("market", ExitReason(
            (s, sim, _) => s.Orders.Market(sim.Id, OrderSide.Sell, sim.Qty(1m), reduceOnly: true), trigger, 49_000m));
}
