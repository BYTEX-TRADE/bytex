using Bytex.Backtest.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;

namespace Bytex.Backtest.Tests;

public sealed class CashCommissionTests
{
    public static TheoryData<decimal, OrderStatus, decimal, decimal> SaleFees => new()
    {
        // Selling 0.010 BTC at 100 adds 1 USDT to the 0.25 USDT already available.
        { 1.24m, OrderStatus.Filled, 0m, 0.01m },
        { 1.25m, OrderStatus.Filled, 0m, 0m },
        { 1.26m, OrderStatus.Rejected, 0.010m, 0.25m },
        { 1.50m, OrderStatus.Rejected, 0.010m, 0.25m },
    };

    [Theory]
    [MemberData(nameof(SaleFees))]
    public void A_sale_can_pay_a_quote_fee_only_from_proceeds_and_free_cash(
        decimal fee, OrderStatus expected, decimal expectedBtc, decimal expectedUsdt)
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions
        {
            StartingBalances = [new Money(0.010m, Currencies.BTC), new Money(0.25m, Currencies.USDT)],
            FeeModel = new FixedQuoteFeeModel(fee),
        });
        MarketOrder? sale = null;
        sim.Quote(1000, 100m, 100.10m)
            .At(1500, s => sale = s.Submit(s.Orders.Market(sim.Id, OrderSide.Sell, sim.Qty(0.010m))))
            .Quote(2000, 100m, 100.10m)
            .Run();

        Assert.Equal((expected, expectedBtc, expectedUsdt),
            (sale!.Status, sim.Balance(Currencies.BTC), sim.Balance(Currencies.USDT)));
    }

    [Fact]
    public void Two_resting_sales_cannot_spend_the_same_cash_on_fees()
    {
        // Each sale brings in 1 USDT at its limit, so each needs another 0.20 USDT for the fee.
        using SimHarness sim = SimHarness.Spot(new SimOptions
        {
            StartingBalances = [new Money(0.020m, Currencies.BTC), new Money(0.25m, Currencies.USDT)],
            FeeModel = new FixedQuoteFeeModel(1.20m),
        });
        LimitOrder? first = null;
        LimitOrder? second = null;
        sim.Quote(1000, 90m, 90.10m)
            .At(1500, s => first = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Sell, sim.Qty(0.010m), sim.Px(100m))))
            .At(1600, s => second = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Sell, sim.Qty(0.010m), sim.Px(100m))))
            .Quote(2000, 90m, 90.10m)
            .Run();

        Assert.Equal(OrderStatus.Accepted, first!.Status);
        Assert.Equal(OrderStatus.Rejected, second!.Status);
        Assert.Equal(new Money(0.010m, Currencies.BTC), sim.Account.BalanceLocked(Currencies.BTC));
        Assert.Equal(new Money(0.20m, Currencies.USDT), sim.Account.BalanceLocked(Currencies.USDT));
        Assert.Equal(new Money(0.05m, Currencies.USDT), sim.Account.BalanceFree(Currencies.USDT));
    }

    public static TheoryData<bool, decimal, OrderStatus, decimal, decimal> BuyFees => new()
    {
        // Spending 1 USDT buys 0.010 BTC, adding to the 0.002 BTC already available.
        { false, 0.012m, OrderStatus.Filled, 0m, 99m },
        { false, 0.013m, OrderStatus.Rejected, 0.002m, 100m },
        { true, 0.012m, OrderStatus.Filled, 0m, 99m },
        { true, 0.013m, OrderStatus.Rejected, 0.002m, 100m },
    };

    [Theory]
    [MemberData(nameof(BuyFees))]
    public void A_buy_counts_the_base_quantity_received_towards_a_base_fee(
        bool quoteQuantity, decimal fee, OrderStatus expected, decimal expectedBtc, decimal expectedUsdt)
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions
        {
            StartingBalances = [new Money(0.002m, Currencies.BTC), new Money(100m, Currencies.USDT)],
            FeeModel = new FixedFeeModel(new Money(fee, Currencies.BTC)),
        });
        Quantity size = sim.Qty(quoteQuantity ? 1m : 0.010m);
        MarketOrder? buy = null;
        sim.Quote(1000, 99.90m, 100m)
            .At(1500, s => buy = s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, size, quoteQuantity: quoteQuantity)))
            .Quote(2000, 99.90m, 100m)
            .Run();

        Assert.Equal((expected, expectedBtc, expectedUsdt),
            (buy!.Status, sim.Balance(Currencies.BTC), sim.Balance(Currencies.USDT)));
    }
}
