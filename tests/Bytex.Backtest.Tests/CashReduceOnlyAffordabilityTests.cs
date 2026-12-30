using Bytex.Backtest.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;

namespace Bytex.Backtest.Tests;

public sealed class CashReduceOnlyAffordabilityTests
{
    private sealed class SellSideQuoteFeeModel(decimal fixedQuoteFee) : FeeModel
    {
        public override Money Commission(Instrument instrument, Order order, Quantity lastQty, Price lastPx, LiquiditySide liquiditySide)
            => order.IsSell ? new Money(fixedQuoteFee, instrument.QuoteCurrency) : Money.Zero(instrument.QuoteCurrency);
    }

    private sealed class BasePercentFeeModel(decimal rate) : FeeModel
    {
        public override Money Commission(Instrument instrument, Order order, Quantity lastQty, Price lastPx, LiquiditySide liquiditySide)
            => new(lastQty.Value * instrument.Multiplier.Value * rate, instrument.BaseCurrency ?? instrument.QuoteCurrency);
    }

    private sealed class FixedExternalFeeModel(decimal amount, Currency currency) : FeeModel
    {
        public override Money Commission(Instrument instrument, Order order, Quantity lastQty, Price lastPx, LiquiditySide liquiditySide)
            => order.IsSell ? new Money(amount, currency) : Money.Zero(currency);
    }

    private sealed class ZeroFeeModel : FeeModel
    {
        public override Money Commission(Instrument instrument, Order order, Quantity lastQty, Price lastPx, LiquiditySide liquiditySide)
            => Money.Zero(instrument.QuoteCurrency);
    }

    [Fact]
    public void Close_all_positions_is_rejected_when_spot_sell_fee_exceeds_proceeds_and_free_quote_cash()
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions
        {
            StartingBalances = [new Money(100m, Currencies.USDT), new Money(0m, Currencies.BTC)],
            FeeModel = new SellSideQuoteFeeModel(150m),
        });

        sim.Quote(1000, 100m, 100m, size: 100m)
            .At(1500, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1m))))
            .Quote(2000, 100m, 100m, size: 100m)
            .At(2500, s => s.CloseAll(sim.Id))
            .Quote(3000, 100m, 100m, size: 100m)
            .Run();

        Order close = sim.Engine.Cache.Orders().Single(o => o.IsSell);
        Assert.Equal(OrderStatus.Rejected, close.Status);
        Assert.Equal("insufficient balance", Assert.IsType<OrderRejected>(close.LastEvent).Reason);
        Assert.Equal(0m, sim.Balance(Currencies.USDT));
        Assert.Equal(1m, sim.Balance(Currencies.BTC));
    }

    [Fact]
    public void Reduce_only_spot_sell_is_rejected_when_base_currency_fee_exceeds_free_base_balance()
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions
        {
            StartingBalances = [new Money(1000m, Currencies.USDT), new Money(0m, Currencies.BTC)],
            FeeModel = new BasePercentFeeModel(0.01m),
            BypassRisk = true,
        });

        Order? sell = null;
        sim.Quote(1000, 100m, 100m, size: 100m)
            .At(1500, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(2m))))
            .Quote(2000, 150m, 150m, size: 100m)
            .At(2500, s => sell = s.Submit(s.Orders.Market(sim.Id, OrderSide.Sell, sim.Qty(1.98m), reduceOnly: true)))
            .Quote(3000, 150m, 150m, size: 100m)
            .Run();

        Assert.Equal(OrderStatus.Rejected, sell!.Status);
        Assert.Equal("insufficient balance", Assert.IsType<OrderRejected>(sell.LastEvent).Reason);
        Assert.Equal(800m, sim.Balance(Currencies.USDT));
        Assert.Equal(1.98m, sim.Balance(Currencies.BTC));
    }

    [Fact]
    public void Reduce_only_dust_spot_sell_is_rejected_when_quote_fee_exceeds_proceeds()
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions
        {
            StartingBalances = [new Money(100m, Currencies.USDT), new Money(0m, Currencies.BTC)],
            FeeModel = new SellSideQuoteFeeModel(1.00m),
            BypassRisk = true,
        });

        Order? sell = null;
        sim.Quote(1000, 100m, 100m, size: 100m)
            .At(1500, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1m))))
            .Quote(2000, 100m, 100m, size: 100m)
            .At(2500, s => sell = s.Submit(s.Orders.Market(sim.Id, OrderSide.Sell, sim.Qty(0.001m), reduceOnly: true)))
            .Quote(3000, 100m, 100m, size: 100m)
            .Run();

        Assert.Equal(OrderStatus.Rejected, sell!.Status);
        Assert.Equal("insufficient balance", Assert.IsType<OrderRejected>(sell.LastEvent).Reason);
        Assert.Equal(0m, sim.Balance(Currencies.USDT));
        Assert.Equal(1m, sim.Balance(Currencies.BTC));
    }

    [Fact]
    public void Close_all_positions_fills_when_proceeds_and_free_cash_exactly_cover_sell_fee()
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions
        {
            StartingBalances = [new Money(150m, Currencies.USDT), new Money(0m, Currencies.BTC)],
            FeeModel = new SellSideQuoteFeeModel(150m),
        });

        sim.Quote(1000, 100m, 100m, size: 100m)
            .At(1500, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1m))))
            .Quote(2000, 100m, 100m, size: 100m)
            .At(2500, s => s.CloseAll(sim.Id))
            .Quote(3000, 100m, 100m, size: 100m)
            .Run();

        Order close = sim.Engine.Cache.Orders().Single(o => o.IsSell);
        Assert.Equal(OrderStatus.Filled, close.Status);
        Assert.Equal(0m, sim.Balance(Currencies.USDT));
        Assert.Equal(0m, sim.Balance(Currencies.BTC));
    }

    [Fact]
    public void Close_all_positions_fills_with_zero_fee_and_no_bracket()
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions
        {
            StartingBalances = [new Money(100m, Currencies.USDT), new Money(0m, Currencies.BTC)],
            FeeModel = new ZeroFeeModel(),
        });

        sim.Quote(1000, 100m, 100m, size: 100m)
            .At(1500, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1m))))
            .Quote(2000, 100m, 100m, size: 100m)
            .At(2500, s => s.CloseAll(sim.Id))
            .Quote(3000, 100m, 100m, size: 100m)
            .Run();

        Order close = sim.Engine.Cache.Orders().Single(o => o.IsSell);
        Assert.Equal(OrderStatus.Filled, close.Status);
        Assert.Equal(100m, sim.Balance(Currencies.USDT));
        Assert.Equal(0m, sim.Balance(Currencies.BTC));
    }

    [Fact]
    public void Reduce_only_spot_sell_is_rejected_when_external_fee_currency_is_missing()
    {
        Currency bnb = Currencies.BNB;
        using SimHarness sim = SimHarness.Spot(new SimOptions
        {
            StartingBalances = [new Money(100m, Currencies.USDT), new Money(0m, Currencies.BTC), new Money(0m, bnb)],
            FeeModel = new FixedExternalFeeModel(0.1m, bnb),
            BypassRisk = true,
        });

        Order? sell = null;
        sim.Quote(1000, 100m, 100m, size: 100m)
            .At(1500, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1m))))
            .Quote(2000, 100m, 100m, size: 100m)
            .At(2500, s => sell = s.Submit(s.Orders.Market(sim.Id, OrderSide.Sell, sim.Qty(1m), reduceOnly: true)))
            .Quote(3000, 100m, 100m, size: 100m)
            .Run();

        Assert.Equal(OrderStatus.Rejected, sell!.Status);
        Assert.Equal("insufficient balance", Assert.IsType<OrderRejected>(sell.LastEvent).Reason);
        Assert.Equal(0m, sim.Balance(bnb));
        Assert.Equal(1m, sim.Balance(Currencies.BTC));
    }

    [Fact]
    public void Parked_oto_children_do_not_lock_unrelated_base_balance()
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions
        {
            StartingBalances = [new Money(1000m, Currencies.USDT), new Money(1m, Currencies.BTC)],
            BypassRisk = true,
        });

        OrderList? bracket = null;
        Order? unrelated = null;
        sim.Quote(1000, 100m, 100.1m, size: 100m)
            .At(1500, s => bracket = s.SubmitList(s.Orders.BracketOrder(
                sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(90m), sim.Px(115m),
                entryPrice: sim.Px(95m), entryType: OrderType.Limit)))
            .At(2000, s => unrelated = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Sell, sim.Qty(1m), sim.Px(105m))))
            .Quote(2500, 100m, 100.1m, size: 100m)
            .Run();

        Assert.Equal(OrderStatus.Accepted, bracket!.First.Status);
        Assert.Equal(OrderStatus.Accepted, bracket.Orders[1].Status);
        Assert.Equal(OrderStatus.Accepted, bracket.Orders[2].Status);
        Assert.Equal(OrderStatus.Accepted, unrelated!.Status);
        Assert.Equal(1m, sim.Account.BalanceLocked(Currencies.BTC)?.Amount ?? 0m);
        Assert.Equal(0m, sim.Account.BalanceFree(Currencies.BTC)?.Amount ?? 0m);
    }

    [Fact]
    public void Amending_parked_oto_exit_succeeds_before_entry_fills()
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions
        {
            StartingBalances = [new Money(1000m, Currencies.USDT), new Money(0m, Currencies.BTC)],
            BypassRisk = true,
        });

        OrderList? bracket = null;
        sim.Quote(1000, 100m, 100.1m, size: 100m)
            .At(1500, s => bracket = s.SubmitList(s.Orders.BracketOrder(
                sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(90m), sim.Px(115m),
                entryPrice: sim.Px(95m), entryType: OrderType.Limit)))
            .At(2000, s => s.Modify(bracket!.Orders[1], triggerPrice: sim.Px(92m)))
            .Quote(2500, 100m, 100.1m, size: 100m)
            .Run();

        Assert.Equal(OrderStatus.Accepted, bracket!.First.Status);
        Assert.Equal(sim.Px(92m), bracket.Orders[1].TriggerPrice);
        Assert.Empty(bracket.Orders[1].Events.OfType<OrderModifyRejected>());
    }

    [Fact]
    public void Amending_active_bracket_exit_succeeds_without_native_contingent_support()
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions
        {
            StartingBalances = [new Money(1000m, Currencies.USDT), new Money(0m, Currencies.BTC)],
            SupportContingentOrders = false,
            BypassRisk = true,
        });

        OrderList? bracket = null;
        sim.Quote(1000, 100m, 100m, size: 100m)
            .At(1500, s => bracket = s.SubmitList(s.Orders.BracketOrder(
                sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(90m), sim.Px(115m))))
            .Quote(2000, 100m, 100m, size: 100m)
            .At(2500, s => s.Modify(bracket!.Orders[1], triggerPrice: sim.Px(92m)))
            .Quote(3000, 100m, 100m, size: 100m)
            .Run();

        Assert.Equal(OrderStatus.Filled, bracket!.First.Status);
        Assert.Equal(sim.Px(92m), bracket.Orders[1].TriggerPrice);
        Assert.Empty(bracket.Orders[1].Events.OfType<OrderModifyRejected>());
        Assert.Equal(0m, sim.Account.BalanceLocked(Currencies.BTC)?.Amount ?? 0m);
    }

    [Fact]
    public void Close_all_positions_fills_while_active_cash_bracket_exits_rest()
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions
        {
            StartingBalances = [new Money(1000m, Currencies.USDT), new Money(0m, Currencies.BTC)],
        });

        OrderList? bracket = null;
        sim.Quote(1000, 100m, 100m, size: 100m)
            .At(1500, s => bracket = s.SubmitList(s.Orders.BracketOrder(
                sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(90m), sim.Px(115m))))
            .Quote(2000, 100m, 100m, size: 100m)
            .At(2500, s => s.CloseAll(sim.Id))
            .Quote(3000, 100m, 100m, size: 100m)
            .Run();

        Order close = sim.Engine.Cache.Orders().Single(o => o.ClientOrderId != bracket!.Orders[1].ClientOrderId && o.ClientOrderId != bracket.Orders[2].ClientOrderId && o.IsSell);
        Assert.Equal(OrderStatus.Filled, close.Status);
        Assert.Equal(0m, sim.Balance(Currencies.BTC));
        Assert.Equal(999.6m, sim.Balance(Currencies.USDT));
    }

    [Fact]
    public void Cash_bracket_exits_are_rejected_on_release_when_base_fee_leaves_balance_short()
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions
        {
            StartingBalances = [new Money(1000m, Currencies.USDT), new Money(0m, Currencies.BTC)],
            FeeModel = new BasePercentFeeModel(0.01m),
            BypassRisk = true,
        });

        OrderList? bracket = null;
        sim.Quote(1000, 100m, 100m, size: 100m)
            .At(1500, s => bracket = s.SubmitList(s.Orders.BracketOrder(
                sim.Id, OrderSide.Buy, sim.Qty(2m), sim.Px(90m), sim.Px(115m))))
            .Quote(2000, 115m, 115.1m, size: 100m)
            .Quote(3000, 115m, 115.1m, size: 100m)
            .Run();

        Assert.Equal(OrderStatus.Filled, bracket!.First.Status);
        Assert.Equal(OrderStatus.Rejected, bracket.Orders[1].Status);
        Assert.Equal("insufficient balance", Assert.IsType<OrderRejected>(bracket.Orders[1].LastEvent).Reason);
        Assert.Equal(OrderStatus.Rejected, bracket.Orders[2].Status);
        Assert.Equal("insufficient balance", Assert.IsType<OrderRejected>(bracket.Orders[2].LastEvent).Reason);
        Assert.Equal(1.98m, sim.Balance(Currencies.BTC));
        Assert.Equal(800m, sim.Balance(Currencies.USDT));
    }

    [Fact]
    public void Cash_bracket_exits_release_and_fill_when_existing_base_covers_base_fee()
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions
        {
            StartingBalances = [new Money(1000m, Currencies.USDT), new Money(0.10m, Currencies.BTC)],
            FeeModel = new BasePercentFeeModel(0.01m),
            BypassRisk = true,
        });

        OrderList? bracket = null;
        sim.Quote(1000, 100m, 100m, size: 100m)
            .At(1500, s => bracket = s.SubmitList(s.Orders.BracketOrder(
                sim.Id, OrderSide.Buy, sim.Qty(2m), sim.Px(90m), sim.Px(115m))))
            .Quote(2000, 115m, 115.1m, size: 100m)
            .Quote(3000, 115m, 115.1m, size: 100m)
            .Run();

        Assert.Equal(OrderStatus.Filled, bracket!.First.Status);
        Assert.Equal(OrderStatus.Filled, bracket.Orders[2].Status);
        Assert.Equal(OrderStatus.Canceled, bracket.Orders[1].Status);
        Assert.Equal(0.06m, sim.Balance(Currencies.BTC));
        Assert.Equal(1030m, sim.Balance(Currencies.USDT));
    }

    [Fact]
    public void Cash_bracket_rejects_unaffordable_stop_while_keeping_affordable_target()
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions
        {
            StartingBalances = [new Money(140m, Currencies.USDT), new Money(0m, Currencies.BTC)],
            FeeModel = new SellSideQuoteFeeModel(150m),
            BypassRisk = true,
        });

        OrderList? bracket = null;
        sim.Quote(1000, 100m, 100m, size: 100m)
            .At(1500, s => bracket = s.SubmitList(s.Orders.BracketOrder(
                sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(90m), sim.Px(115m))))
            .Quote(2000, 115m, 115.1m, size: 100m)
            .Quote(3000, 115m, 115.1m, size: 100m)
            .Run();

        Assert.Equal(OrderStatus.Filled, bracket!.First.Status);
        Assert.Equal(OrderStatus.Rejected, bracket.Orders[1].Status);
        Assert.Equal("insufficient balance", Assert.IsType<OrderRejected>(bracket.Orders[1].LastEvent).Reason);
        Assert.Equal(OrderStatus.Filled, bracket.Orders[2].Status);
        Assert.Equal(0m, sim.Balance(Currencies.BTC));
        Assert.Equal(5m, sim.Balance(Currencies.USDT));
    }

    [Fact]
    public void Cash_bracket_with_partial_entry_fill_and_quote_fee_releases_resized_exits()
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions
        {
            StartingBalances = [new Money(1000m, Currencies.USDT), new Money(0m, Currencies.BTC)],
            FeeModel = new SellSideQuoteFeeModel(10m),
            BypassRisk = true,
        });

        OrderList? bracket = null;
        sim.Quote(1000, 100m, 100.1m, size: 100m)
            .At(1500, s => bracket = s.SubmitList(s.Orders.BracketOrder(
                sim.Id, OrderSide.Buy, sim.Qty(2m), sim.Px(90m), sim.Px(115m),
                entryPrice: sim.Px(99m), entryType: OrderType.Limit)))
            .Quote(2000, 98.9m, 99m, size: 1m)
            .At(2500, s => s.Cancel(bracket!.First))
            .Quote(3000, 115m, 115.1m, size: 10m)
            .Run();

        Assert.Equal(OrderStatus.Canceled, bracket!.First.Status);
        Assert.Equal(1m, bracket.First.FilledQuantity.Value);
        Assert.Equal(1m, bracket.Orders[2].Quantity.Value);
        Assert.Equal(OrderStatus.Filled, bracket.Orders[2].Status);
        Assert.Equal(0m, sim.Balance(Currencies.BTC));
        Assert.Equal(1006m, sim.Balance(Currencies.USDT));
    }

    [Fact]
    public void Amending_active_reduce_only_sell_price_down_is_rejected_when_quote_fee_exceeds_proceeds()
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions
        {
            StartingBalances = [new Money(100m, Currencies.USDT), new Money(0m, Currencies.BTC)],
            FeeModel = new SellSideQuoteFeeModel(100m),
            BypassRisk = true,
        });

        Order? sell = null;
        sim.Quote(1000, 100m, 100m, size: 100m)
            .At(1500, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1m))))
            .Quote(2000, 100m, 100.1m, size: 100m)
            .At(2200, s => sell = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Sell, sim.Qty(1m), sim.Px(120m), reduceOnly: true)))
            .At(2500, s => s.Modify(sell!, price: sim.Px(80m)))
            .Quote(3000, 100m, 100.1m, size: 100m)
            .Run();

        Assert.Equal(OrderStatus.Accepted, sell!.Status);
        Assert.Equal(sim.Px(120m), sell.Price);
        OrderModifyRejected rejected = Assert.Single(sell.Events.OfType<OrderModifyRejected>());
        Assert.Equal("insufficient balance", rejected.Reason);
    }

    [Fact]
    public void Reduce_only_sell_is_rejected_when_free_base_is_locked_by_non_reduce_only_sell()
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions
        {
            StartingBalances = [new Money(100m, Currencies.USDT), new Money(0m, Currencies.BTC)],
            FeeModel = new ZeroFeeModel(),
            BypassRisk = true,
        });

        Order? reduceOnlySell = null;
        sim.Quote(1000, 100m, 100m, size: 100m)
            .At(1500, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1m))))
            .Quote(2000, 100m, 100.1m, size: 100m)
            .At(2200, s => s.Submit(s.Orders.Limit(sim.Id, OrderSide.Sell, sim.Qty(1m), sim.Px(120m))))
            .At(2500, s => reduceOnlySell = s.Submit(s.Orders.Market(sim.Id, OrderSide.Sell, sim.Qty(1m), reduceOnly: true)))
            .Quote(3000, 100m, 100.1m, size: 100m)
            .Run();

        Assert.Equal(OrderStatus.Rejected, reduceOnlySell!.Status);
        Assert.Equal("insufficient balance", Assert.IsType<OrderRejected>(reduceOnlySell.LastEvent).Reason);
        Assert.Equal(1m, sim.Balance(Currencies.BTC));
    }
}
