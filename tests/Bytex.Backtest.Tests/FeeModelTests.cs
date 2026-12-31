using Bytex.Backtest.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Timing;
using Bytex.Core.Trading;

namespace Bytex.Backtest.Tests;

// Why: fees are the difference between a profitable and an unprofitable high-turnover strategy, so every model is
// pinned to hand-computed amounts, the right currency, and the right maker/taker rate.
public sealed class FeeModelTests
{
    [Fact]
    public void Configuration_cannot_bypass_fee_range_checks()
    {
        FeeSettings valid = new() { Mode = FeeSettings.CustomMode, Maker = 0m, Taker = FeeSettings.MaxRate };
        Assert.IsType<RateFeeModel>(FeeModel.From(valid));
        Assert.Throws<ArgumentException>(() => FeeModel.From(valid with { Maker = -0.01m }));
        Assert.Throws<ArgumentException>(() => FeeModel.From(valid with { Taker = 0.051m }));
        Assert.Throws<ArgumentException>(() => FeeModel.From(new FeeSettings { Mode = FeeSettings.FixedMode, PerFill = -1m }));
    }

    [Fact]
    public void A_linear_swap_uses_its_settlement_currency_for_collateral_and_fees()
    {
        var swap = new CryptoPerpetual(new InstrumentSpec
        {
            Id = new MarketKey(new Symbol("BTC-USD"), TestInstruments.Sim),
            AssetClass = AssetClass.Crypto, InstrumentClass = InstrumentClass.Swap,
            BaseCurrency = Currencies.BTC, QuoteCurrency = Currencies.USD, SettlementCurrency = Currencies.USDC,
            PricePrecision = 1, PriceIncrement = new Price(0.1m, 1),
            SizePrecision = 0, SizeIncrement = new Quantity(1m, 0), TakerFee = 0.0005m,
        });
        using SimHarness sim = SimHarness.For(swap, new SimOptions
        {
            AccountType = AccountType.Margin,
            DefaultLeverage = 10m,
            StartingBalances = [new Money(100_000m, Currencies.USDC)],
            BypassRisk = true,
        });
        sim.Quote(1000, 50_000m, 50_000m)
            .At(1500, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1m))))
            .Quote(2000, 50_000m, 50_000m).Run();
        Assert.Equal(99_975m, sim.Balance(Currencies.USDC));
        Assert.Equal(new Money(5000m, Currencies.USDC), sim.Account.BalanceLocked(Currencies.USDC));
        foreach (FeeModel fee in new FeeModel[] { new RateFeeModel(0, 0.0005m), new PercentFeeModel(0.0005m), new FixedQuoteFeeModel(25m) })
        {
            Assert.Equal(new Money(25m, Currencies.USDC), fee.Commission(swap, AnyOrder(swap), sim.Qty(1m), sim.Px(50_000m), LiquiditySide.Taker));
        }
    }

    private sealed class FixedNotionalContract() : Instrument(new InstrumentSpec
    {
        Id = new MarketKey(new Symbol("FIXED"), TestInstruments.Sim),
        AssetClass = AssetClass.Crypto, InstrumentClass = InstrumentClass.Swap,
        QuoteCurrency = Currencies.USD, SettlementCurrency = Currencies.USDC,
        PricePrecision = 2, PriceIncrement = new Price(0.01m, 2),
        SizePrecision = 0, SizeIncrement = new Quantity(1m, 0),
    })
    {
        public override Money NotionalValue(Quantity quantity, Price price, bool useQuoteForInverse = false) =>
            new(quantity.Value * 125m, QuoteCurrency);
    }

    [Fact]
    public void CustomRatesUseTheContractsOverriddenNotional()
    {
        var contract = new FixedNotionalContract();
        var order = AnyOrder(contract);
        var quantity = contract.MakeQuantity(2m);
        var price = contract.MakePrice(100m);
        var expected = new Money(0.125m, Currencies.USDC);

        Assert.Equal(expected, new RateFeeModel(0m, 0.0005m).Commission(contract, order, quantity, price, LiquiditySide.Taker));
        Assert.Equal(expected, new PercentFeeModel(0.0005m).Commission(contract, order, quantity, price, LiquiditySide.Maker));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CustomRatesMatchVenueFeesWhenSettlementIsFinerThanQuote(bool separateRates)
    {
        var swap = new CryptoPerpetual(new InstrumentSpec
        {
            Id = new MarketKey(new Symbol("BTC-USD"), TestInstruments.Sim),
            AssetClass = AssetClass.Crypto, InstrumentClass = InstrumentClass.Swap,
            BaseCurrency = Currencies.BTC, QuoteCurrency = Currencies.USD, SettlementCurrency = Currencies.USDC,
            PricePrecision = 1, PriceIncrement = new Price(0.1m, 1),
            SizePrecision = 3, SizeIncrement = new Quantity(0.001m, 3), TakerFee = 0.0005m,
        });
        FeeModel fee = separateRates ? new RateFeeModel(0m, swap.TakerFee) : new PercentFeeModel(swap.TakerFee);
        var order = AnyOrder(swap);
        var size = swap.MakeQuantity(0.001m);
        var price = swap.MakePrice(50_004m);
        var expected = new Money(0.025002m, Currencies.USDC);

        Assert.Equal(expected, new MakerTakerFeeModel().Commission(swap, order, size, price, LiquiditySide.Taker));
        Assert.Equal(expected, fee.Commission(swap, order, size, price, LiquiditySide.Taker));
    }

    [Fact]
    public void A_negative_trade_price_does_not_reverse_fees_or_rebates()
    {
        var spot = TestInstruments.Spot();
        var rate = new RateFeeModel(-0.001m, 0.002m);
        var order = AnyOrder(spot);
        var price = new Price(-20m, 2);
        Assert.Equal(0.04m, rate.Commission(spot, order, order.Quantity, price, LiquiditySide.Taker).Amount);
        Assert.Equal(-0.02m, rate.Commission(spot, order, order.Quantity, price, LiquiditySide.Maker).Amount);
        Assert.Equal(0.04m, new PercentFeeModel(0.002m).Commission(spot, order, order.Quantity, price, LiquiditySide.Taker).Amount);
    }

    private static MarketOrder AnyOrder(Instrument instrument) =>
        new OrderFactory(new ModuleHostId("TRADER-001"), new StrategyId("Fees-001"), new TestClock(Scripted.Epoch))
            .Market(instrument.Id, OrderSide.Buy, instrument.MakeQuantity(1m));

    [Theory]
    // Spot instrument: maker 0.1 %, taker 0.2 %. Notional = quantity * price.
    [InlineData(2, 100.00, LiquiditySide.Maker, 0.2)] // 200 * 0.001
    [InlineData(2, 100.00, LiquiditySide.Taker, 0.4)] // 200 * 0.002
    [InlineData(0.5, 40000.00, LiquiditySide.Maker, 20)] // 20 000 * 0.001
    [InlineData(0.5, 40000.00, LiquiditySide.Taker, 40)]
    [InlineData(0.001, 0.01, LiquiditySide.Taker, 0.00000002)] // 0.00001 * 0.002, still representable at 8 decimals
    public void Maker_taker_model_charges_the_instrument_rate_for_the_liquidity_side_in_quote_currency(decimal quantity, decimal price, LiquiditySide side, decimal expected)
    {
        CurrencyPair spot = TestInstruments.Spot();

        Money fee = new MakerTakerFeeModel().Commission(spot, AnyOrder(spot), spot.MakeQuantity(quantity), spot.MakePrice(price), side);

        Assert.Equal(new Money(expected, Currencies.USDT), fee);
    }

    [Fact]
    public void Maker_taker_model_charges_inverse_contracts_in_the_base_currency()
    {
        // 10 000 USD contracts at 50 000 are worth 10 000 / 50 000 = 0.2 BTC; taker 0.05 % of that is 0.0001 BTC.
        CryptoPerpetual inverse = TestInstruments.InversePerp();

        Money fee = new MakerTakerFeeModel().Commission(inverse, AnyOrder(inverse), inverse.MakeQuantity(10_000m), inverse.MakePrice(50_000m), LiquiditySide.Taker);

        Assert.Equal(new Money(0.0001m, Currencies.BTC), fee);
    }

    [Theory]
    [InlineData(1, 100.00, LiquiditySide.Maker)]
    [InlineData(250, 43210.55, LiquiditySide.Taker)]
    public void Fixed_model_charges_the_same_amount_whatever_the_size_price_or_liquidity_side(decimal quantity, decimal price, LiquiditySide side)
    {
        CurrencyPair spot = TestInstruments.Spot();
        FixedFeeModel model = new(new Money(1.25m, Currencies.USD));

        Money fee = model.Commission(spot, AnyOrder(spot), spot.MakeQuantity(quantity), spot.MakePrice(price), side);

        Assert.Equal(new Money(1.25m, Currencies.USD), fee);
    }

    [Theory]
    // 0.05 % of notional, identical for makers and takers.
    [InlineData(2, 100.00, LiquiditySide.Maker, 0.1)]
    [InlineData(2, 100.00, LiquiditySide.Taker, 0.1)]
    [InlineData(3, 1234.56, LiquiditySide.Taker, 1.85184)] // 3703.68 * 0.0005
    public void Percent_model_charges_a_flat_share_of_notional(decimal quantity, decimal price, LiquiditySide side, decimal expected)
    {
        CurrencyPair spot = TestInstruments.Spot();

        Money fee = new PercentFeeModel(0.0005m).Commission(spot, AnyOrder(spot), spot.MakeQuantity(quantity), spot.MakePrice(price), side);

        Assert.Equal(new Money(expected, Currencies.USDT), fee);
    }

    [Fact]
    public void Venue_uses_maker_taker_fees_by_default_and_reports_them_on_each_fill()
    {
        using SimHarness sim = SimHarness.Spot();
        MarketOrder? taker = null;
        LimitOrder? maker = null;
        sim.Quote(1000, 100.00m, 100.10m)
            .At(1500, s =>
            {
                taker = s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(2m)));
                maker = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(2m), sim.Px(99.00m)));
            })
            .Quote(2000, 98.80m, 98.90m)
            .Run();

        Assert.Equal(new Money(0.4004m, Currencies.USDT), sim.SingleFill(taker!).Commission); // 2 * 100.10 * 0.002
        Assert.Equal(new Money(0.198m, Currencies.USDT), sim.SingleFill(maker!).Commission); // 2 * 99.00 * 0.001
    }

    [Fact]
    public void Fee_charged_in_a_third_currency_is_debited_from_that_currency_only()
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions
        {
            FeeModel = new FixedFeeModel(new Money(0.5m, Currencies.USDC)),
            StartingBalances = [new Money(1000m, Currencies.USDT), new Money(10m, Currencies.USDC)],
        });
        sim.Quote(1000, 100.00m, 100.00m)
            .At(1500, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1m))))
            .Quote(2000, 100.00m, 100.00m)
            .Run();

        Assert.Equal(900m, sim.Balance(Currencies.USDT));
        Assert.Equal(9.5m, sim.Balance(Currencies.USDC));
        Assert.Equal(1m, sim.Balance(Currencies.BTC));
    }

    [Fact]
    public void Commissions_accumulate_on_the_order_and_on_the_position()
    {
        using SimHarness sim = SimHarness.Perp(new SimOptions { FeeModel = new FixedFeeModel(new Money(3m, Currencies.USDT)) });
        MarketOrder? open = null;
        sim.Quote(1000, 50_000.0m, 50_000.0m)
            .At(1500, s => open = s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1m))))
            .At(1600, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Sell, sim.Qty(1m))))
            .Quote(2000, 50_000.0m, 50_000.0m)
            .Run();

        Assert.Equal(new Money(3m, Currencies.USDT), open!.Commissions[Currencies.USDT]);
        Assert.Equal(new Money(6m, Currencies.USDT), Assert.Single(sim.Positions).Commissions[Currencies.USDT]);
        Assert.Equal(new Money(-6m, Currencies.USDT), sim.Positions[0].RealizedPnl); // flat round trip, fees only
    }
}
