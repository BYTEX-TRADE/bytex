using Bytex.Backtest.Tests.Support;
using Bytex.Core.Engines;
using Bytex.Core.Model;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;

namespace Bytex.Backtest.Tests;

public class QuoteQuantityExposureTests
{
    // A 500 USDT sell at 100 is 5 contracts. Against a long of 1 it closes the long and opens a short, and after
    // 0.1 has traded, 4.9 contracts still rest. A second sell of 6 at 110 would take the account short 10,
    // 1,100 USDT, above the 1,000 USDT limit. The same first sell written as 5 contracts gets the second denied.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_partly_filled_flipping_sell_still_counts_against_max_exposure(bool quoteQuantity)
    {
        using SimHarness sim = SimHarness.Perp(new SimOptions
        {
            Limits = new RiskLimits { MaxExposure = RiskLimit.Of(new Money(1_000m, Currencies.USDT)) },
        });
        LimitOrder first = null!;
        LimitOrder second = null!;

        sim.Quote(0, 99.9m, 100.0m, 10m)
            .At(1_000, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1m))))
            .At(2_000, s => first = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Sell, quoteQuantity ? new Quantity(500m, 2) : sim.Qty(5m),
                sim.Px(100.0m), quoteQuantity: quoteQuantity)))
            .Quote(3_000, 100.0m, 100.1m, 0.1m)
            .Quote(4_000, 99.9m, 100.0m, 10m)
            .At(5_000, s => second = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Sell, sim.Qty(6m), sim.Px(110.0m))))
            .Quote(6_000, 99.9m, 100.0m, 10m)
            .Quote(7_000, 110.0m, 110.1m, 100m)
            .Quote(8_000, 110.0m, 110.1m, 100m)
            .Run();

        Assert.Equal(OrderStatus.Filled, first.Status);
        Assert.Equal(OrderStatus.Denied, second.Status);
        Assert.Equal(-4m, sim.Positions.Sum(position => position.SignedQuantity));
    }
}
