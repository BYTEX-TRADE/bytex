using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Tests.Support;
using Bytex.Core.Trading;

namespace Bytex.Core.Tests.Trading;

// Why: R3.11 - a TWAP works one order as equal slices at an even pace. When the even size does not fall on the size
// step, what is left over has to be spread over the slices, not piled onto the last one: an order sent mostly in its
// final interval is not paced at all.
public class TwapScheduleTests
{
    [Fact]
    public void A_size_that_does_not_divide_into_whole_steps_is_spread_so_no_slice_is_more_than_one_step_above_another()
    {
        // 0.019 BTC over ten one-second intervals on a 0.001 step: the even size is 0.0019, so every slice is 0.001 or
        // 0.002 (nine of 0.002 and one of 0.001 add up to 0.019). Nothing larger is needed anywhere.
        using TradingRuntimeHarness h = new();
        h.TradingRuntime.ModuleHost.AddOrderSchedule(new TwapSchedule(new TwapScheduleConfig { Horizon = TimeSpan.FromSeconds(10), Interval = TimeSpan.FromSeconds(1) }));
        ProbeStrategy strategy = h.StartWithStrategy();

        MarketOrder parent = strategy.Factory.Market(TestIds.BtcUsdt, OrderSide.Buy, Quantity.Parse("0.019"), orderScheduleId: TwapSchedule.DefaultOrderScheduleId);
        strategy.DoSubmit(parent);
        h.Clock.AdvanceAndRun(TestOrders.T0 + TimeSpan.FromSeconds(10));

        decimal[] slices = h.Client.Received<SubmitOrder>().Select(c => c.Order.Quantity.Value).ToArray();
        Assert.Equal(10, slices.Length);
        Assert.Equal(0.019m, slices.Sum());
        Assert.All(slices, q => Assert.InRange(q, 0.001m, 0.002m));
    }
}
