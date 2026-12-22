using System.Globalization;
using Bytex.Backtest.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;

namespace Bytex.Backtest.Tests;

public sealed class ExecutionBudgetTests
{
    [Theory]
    [InlineData(OrderSide.Buy, 100.01, 100.02)]
    [InlineData(OrderSide.Sell, 99.98, 99.97)]
    public void Slippage_is_applied_to_each_executed_book_price(OrderSide side, decimal first, decimal second)
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions { FillModel = new FillModel(probSlippage: 1m) });
        sim.BookDepth(1000, 99.99m, 100m, 1m, 3)
            .At(1500, s => s.Submit(s.Orders.Market(sim.Id, side, sim.Qty(2m))))
            .BookSnapshot(2000, 99.99m, 100m, 1m, 3).Run();
        Assert.Equal([first, second], sim.Events.OfType<OrderFilled>().Select(f => f.LastPx.Value));
    }

    [Fact]
    public void A_stop_can_slip_one_tick_on_the_book()
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions { FillModel = new FillModel(probFillOnStop: 0m) });
        sim.BookDepth(1000, 99.99m, 100m, 1m, 3)
            .At(1500, s => s.Submit(s.Orders.StopMarket(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(101m))))
            .BookSnapshot(2000, 100.99m, 101m, 1m, 3).Run();
        Assert.Equal(101.01m, Assert.Single(sim.Events.OfType<OrderFilled>()).LastPx.Value);
    }

    private static SimHarness Contracts(decimal multiplier, bool inverse, decimal lot = 1m)
    {
        CryptoPerpetual instrument = new(new InstrumentSpec
        {
            Id = new MarketKey(new Symbol("CONTRACT"), TestInstruments.Sim),
            AssetClass = AssetClass.Crypto,
            InstrumentClass = InstrumentClass.Swap,
            QuoteCurrency = Currencies.USDT,
            BaseCurrency = Currencies.BTC,
            SettlementCurrency = inverse ? Currencies.BTC : Currencies.USDT,
            PricePrecision = 2,
            SizePrecision = 0,
            PriceIncrement = new Price(0.01m, 2),
            SizeIncrement = new Quantity(lot, 0),
            Multiplier = new Quantity(multiplier, 2),
            IsInverse = inverse,
            MarginInit = 0.05m,
            MarginMaint = 0.025m,
        });
        return SimHarness.For(instrument, new SimOptions
        {
            AccountType = AccountType.Margin,
            DefaultLeverage = 10m,
            StartingBalances = [new Money(1_000_000m, instrument.SettlementCurrency)],
            BypassRisk = true,
        });
    }

    [Theory]
    [InlineData(0.01, false, 50000, 2)]
    [InlineData(10, false, 100, 1)]
    [InlineData(100, true, 50000, 10)]
    public void Quote_budget_buys_the_contract_face(decimal multiplier, bool inverse, decimal price, decimal expected)
    {
        using SimHarness sim = Contracts(multiplier, inverse);
        sim.Quote(1000, price, price, size: 100m)
            .At(1500, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1000m), quoteQuantity: true)))
            .Quote(2000, price, price).Run();
        Assert.Equal(expected, Assert.Single(sim.Events.OfType<OrderFilled>()).LastQty.Value);
    }

    [Fact]
    public void Quote_buy_reserves_its_budget_once_plus_commission()
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions
        {
            StartingBalances = [new Money(1100m, Currencies.USDT)], BypassRisk = true,
        });
        sim.Quote(1000, 100m, 101m)
            .At(1500, s => s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1000m), sim.Px(100m), quoteQuantity: true)))
            .Quote(2000, 100m, 101m).Run();
        Assert.Empty(sim.Events.OfType<OrderRejected>());
        Assert.Equal(new Money(1002m, Currencies.USDT), sim.Account.BalanceLocked(Currencies.USDT));
    }

    [Fact]
    public void Quote_walk_spends_only_the_remaining_cash_at_each_level()
    {
        using SimHarness sim = SimHarness.Spot();
        MarketOrder? order = null;
        sim.BookDepth(1000, 99.99m, 100m, 1m, 3)
            .At(1500, s => order = s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(250m), quoteQuantity: true)))
            .BookSnapshot(2000, 99.99m, 100m, 1m, 3).Run();
        Assert.Equal(OrderStatus.Filled, order!.Status);
        Assert.Equal([1m, 1m, 0.499m], sim.Fills(order).Select(f => f.LastQty.Value));
        Assert.InRange(sim.Fills(order).Sum(f => f.LastQty.Value * f.LastPx.Value), 249.90m, 250m);
    }

    [Fact]
    public void Quote_order_completes_across_bars_without_dividing_the_remaining_units_again()
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions { BarVolumeShare = 0.1m });
        MarketOrder? order = null;
        sim.Bar(1000, 100m, 100m, 100m, 100m, volume: 10m)
            .At(1500, s => order = s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(200m), quoteQuantity: true)))
            .Bar(2000, 100m, 100m, 100m, 100m, volume: 10m).Run();
        Assert.Equal(OrderStatus.Filled, order!.Status);
        Assert.Equal([1m, 1m], sim.Fills(order).Select(f => f.LastQty.Value));
    }

    [Fact]
    public void Quote_fok_compares_depth_in_executable_units()
    {
        using SimHarness sim = SimHarness.Spot();
        sim.BookDepth(1000, 99.99m, 100m, 10m, 3)
            .At(1500, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(500m), TimeInForce.Fok, quoteQuantity: true)))
            .BookSnapshot(2000, 99.99m, 100m, 10m, 3).Run();
        Assert.Equal(5m, Assert.Single(sim.Events.OfType<OrderFilled>()).LastQty.Value);
    }

    [Fact]
    public void A_refusal_includes_an_invariant_conversion_price()
    {
        CultureInfo previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo comma = (CultureInfo)CultureInfo.InvariantCulture.Clone();
            comma.NumberFormat.NumberDecimalSeparator = ",";
            CultureInfo.CurrentCulture = comma;
            using SimHarness sim = Contracts(1m, false);
            sim.Quote(1000, 100m, 100.25m)
                .At(1500, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1m), quoteQuantity: true)))
                .Quote(2000, 100m, 100.25m).Run();
            Assert.Contains("100.25", Assert.Single(sim.Events.OfType<OrderRejected>()).Reason, StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Theory]
    [InlineData(TimeInForce.Fok)]
    [InlineData(TimeInForce.Ioc)]
    public void Immediate_limits_without_an_ask_never_take_a_later_quote(TimeInForce tif)
    {
        using SimHarness sim = SimHarness.Spot();
        LimitOrder? order = null;
        sim.At(500, s => order = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(100m), tif)))
            .Quote(1000, 99m, 99.50m).Quote(2000, 99m, 99.50m).Run();
        Assert.Equal(OrderStatus.Canceled, order!.Status);
        Assert.Empty(sim.Fills(order));
    }

    [Theory]
    [InlineData(TimeInForce.Fok, 0)]
    [InlineData(TimeInForce.Gtc, 2)]
    public void Reduce_only_book_walk_obeys_the_position_before_and_after_a_fill(TimeInForce tif, decimal expected)
    {
        using SimHarness sim = SimHarness.Perp();
        LimitOrder? order = null;
        sim.BookDepth(1000, 100m, 101m, 5m, 2)
            .At(1200, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(2m))))
            .At(1500, s => order = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Sell, sim.Qty(3m), sim.Px(100m), tif, reduceOnly: true)))
            .BookSnapshot(2000, 99m, 101m, 5m, 2).Run();
        Assert.Equal(expected, order!.FilledQuantity.Value);
        Assert.Equal(OrderStatus.Canceled, order.Status);
        Assert.Equal(0, sim.Exchange.Bounded.Fills);
    }

    [Fact]
    public void Fok_counts_whole_lots_per_level_instead_of_pooling_fractional_lots()
    {
        using SimHarness sim = Contracts(1m, false, lot: 10m);
        var book = Scripted.BookDepth(sim.Instrument, 1000, 99m, 100m, 20m, 2);
        sim.Engine.AddData([book with
        {
            Deltas = book.Deltas.Select(d => d with { Order = d.Order with { Size = new Quantity(15m, 0) } }).ToArray(),
        }]);
        LimitOrder? order = null;
        sim.At(1500, s => order = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(30m), sim.Px(101m), TimeInForce.Fok)))
            .BookSnapshot(2000, 99m, 100m, 100m, 2).Run();
        Assert.Equal(OrderStatus.Canceled, order!.Status);
        Assert.Empty(sim.Fills(order));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void A_fill_callback_cannot_steal_a_level_reserved_by_the_current_walk(int size)
    {
        using SimHarness sim = SimHarness.Spot();
        MarketOrder? nested = null;
        bool sent = false;
        sim.Engine.TradingRuntime.MessageBus.Subscribe("events.*", e =>
        {
            if (e is OrderFilled && !sent)
            {
                sent = true;
                nested = sim.Strategy.Submit(sim.Strategy.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1m)));
            }
        });
        sim.BookDepth(1000, 99.99m, 100m, 1m, 3)
            .At(1500, s => s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(size), sim.Px(100.02m), TimeInForce.Fok)))
            .BookSnapshot(2000, 99.99m, 100m, 1m, 3).Run();
        Assert.Equal(100m + (size * 0.01m), sim.SingleFill(nested!).LastPx.Value);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(0.1, 10)]
    public void One_bar_has_one_participation_budget_for_both_sides(decimal share, decimal expected)
    {
        using SimHarness sim = SimHarness.Perp(new SimOptions { BarVolumeShare = share });
        decimal? observed = null;
        sim.Bar(1000, 100m, 100m, 100m, 100m, volume: 100m)
            .At(1200, s =>
            {
                s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(7m)));
                s.Submit(s.Orders.Market(sim.Id, OrderSide.Sell, sim.Qty(7m)));
            })
            .At(1400, _ => observed = sim.Events.OfType<OrderFilled>().Sum(f => f.LastQty.Value))
            .Bar(2000, 100m, 100m, 100m, 100m, volume: 100m).Run();
        Assert.Equal(expected, observed);
    }

    [Fact]
    public void A_trade_after_a_candle_has_its_own_liquidity()
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions { BarVolumeShare = 0.1m });
        sim.Bar(1000, 100m, 100m, 100m, 100m, volume: 10m)
            .Trade(1500, 102m, 10m)
            .At(1700, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(3m))))
            .Trade(2000, 102m).Run();
        Assert.Equal(3m, Assert.Single(sim.Events.OfType<OrderFilled>()).LastQty.Value);
    }

    [Fact]
    public void A_quote_cannot_reuse_the_previous_print_size()
    {
        using SimHarness sim = SimHarness.Spot();
        sim.Quote(1000, 99m, 101m)
            .At(1200, s => s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(5m), sim.Px(99.5m))))
            .Trade(1300, 100m, 5m)
            .Quote(1400, 99m, 99.49m, size: 1m).Run();
        Assert.Equal(1m, Assert.Single(sim.Events.OfType<OrderFilled>()).LastQty.Value);
    }

    [Fact]
    public void Whole_fills_ignores_the_displayed_slice()
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions { FillSizing = FillSizing.WholeFills });
        sim.Quote(1000, 99m, 101m)
            .At(1200, s => s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(5m), sim.Px(99.5m), displayQuantity: sim.Qty(1m))))
            .Quote(1400, 99m, 99.49m, size: 1m).Run();
        Assert.Equal(5m, Assert.Single(sim.Events.OfType<OrderFilled>()).LastQty.Value);
    }

    [Fact]
    public void Quote_budget_handles_tiny_price_and_step_without_dividing_by_zero()
    {
        CurrencyPair micro = new(new InstrumentSpec
        {
            Id = new MarketKey(new Symbol("MICROUSDT"), TestInstruments.Sim),
            AssetClass = AssetClass.Crypto,
            InstrumentClass = InstrumentClass.Spot,
            QuoteCurrency = Currencies.USDT,
            BaseCurrency = Currencies.BTC,
            PricePrecision = 15,
            SizePrecision = 14,
            PriceIncrement = new Price(1e-15m, 15),
            SizeIncrement = new Quantity(1e-14m, 14),
            Multiplier = new Quantity(1m, 0),
        });
        using SimHarness sim = SimHarness.For(micro, new SimOptions
        {
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(100m, Currencies.USDT)],
            BypassRisk = true,
        });
        sim.Quote(1000, 1e-15m, 1e-15m, size: 10_000m)
            .At(1500, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, new Quantity(1e-12m, 12), quoteQuantity: true)))
            .Quote(2000, 1e-15m, 1e-15m, size: 10_000m).Run();

        Assert.Equal(1000m, Assert.Single(sim.Events.OfType<OrderFilled>()).LastQty.Value);
    }

    [Fact]
    public void Quote_budget_handles_large_price_and_step_without_overflowing()
    {
        CurrencyPair macro = new(new InstrumentSpec
        {
            Id = new MarketKey(new Symbol("MACROUSDT"), TestInstruments.Sim),
            AssetClass = AssetClass.Crypto,
            InstrumentClass = InstrumentClass.Spot,
            QuoteCurrency = Currencies.USDT,
            BaseCurrency = Currencies.BTC,
            PricePrecision = 0,
            SizePrecision = 0,
            PriceIncrement = new Price(1e18m, 0),
            SizeIncrement = new Quantity(1e12m, 0),
            Multiplier = new Quantity(1m, 0),
        });
        using SimHarness sim = SimHarness.For(macro, new SimOptions
        {
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(100_000m, Currencies.USDT)],
            BypassRisk = true,
        });
        sim.Quote(1000, 1e18m, 1e18m, size: 10m)
            .At(1500, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, new Quantity(1e18m, 0), quoteQuantity: true)))
            .Quote(2000, 1e18m, 1e18m, size: 10m).Run();

        Assert.Single(sim.Events.OfType<OrderRejected>());
    }
}
