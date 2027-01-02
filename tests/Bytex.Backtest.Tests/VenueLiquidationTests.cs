using Bytex.Backtest.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;

namespace Bytex.Backtest.Tests;

public sealed class VenueLiquidationTests
{
    private static SimOptions Thin => new()
    {
        AccountType = AccountType.Margin,
        StartingBalances = [new Money(2600m, Currencies.USDT)],
        DefaultLeverage = 20m,
        FeeModel = new FixedFeeModel(Money.Zero(Currencies.USDT)),
    };

    [Fact]
    public void Venue_liquidation_does_not_wait_on_customer_latency()
    {
        using SimHarness sim = SimHarness.Perp(Thin with { LatencyModel = LatencyModel.Uniform(TimeSpan.FromMilliseconds(500)) });
        sim.Quote(1000, 50000m, 50000m)
            .At(1100, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1m))))
            .Quote(2100, 47400m, 47400m)
            .Quote(2200, 47300m, 47300m)
            .Quote(2300, 47200m, 47200m)
            .Quote(3200, 47000m, 47000m).Run();

        Assert.Single(sim.Exchange.Liquidations);
        Order close = Assert.Single(sim.Engine.Cache.Orders(), o => o.Tags?.Contains(SimulatedExchange.LiquidationTag) == true);
        Assert.Equal(Scripted.Ms(2100), sim.SingleFill(close).EventTime);
        Assert.Equal(0m, sim.Balance(Currencies.USDT));
        Assert.True(Assert.Single(sim.Positions).IsClosed);
    }

    [Fact]
    public void One_forced_close_survives_partial_execution_across_candles()
    {
        using SimHarness sim = SimHarness.Perp(Thin);
        sim.Quote(1000, 50000m, 50000m)
            .At(1100, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1m))))
            .Bar(2000, 47400m, 47400m, 47400m, 47400m, 5m)
            .Bar(3000, 47400m, 47400m, 47400m, 47400m, 3m)
            .Bar(4000, 47400m, 47400m, 47400m, 47400m, 5m).Run();

        Assert.Single(sim.Exchange.Liquidations);
        Order close = Assert.Single(sim.Engine.Cache.Orders(), o => o.Tags?.Contains(SimulatedExchange.LiquidationTag) == true);
        Assert.Equal(new[] { .5m, .3m, .2m }, sim.Fills(close).Select(f => f.LastQty.Value));
        Assert.Equal(OrderStatus.Filled, close.Status);
        Assert.True(Assert.Single(sim.Positions).IsClosed);
    }

    [Theory]
    [InlineData(BarExecutionMode.OhlcPath, true)]
    [InlineData(BarExecutionMode.CloseOnly, false)]
    public void Margin_is_checked_at_each_observed_bar_price(BarExecutionMode mode, bool breach)
    {
        using SimHarness sim = SimHarness.Perp(Thin with { BarExecution = mode });
        sim.Quote(1000, 50000m, 50000m)
            .At(1100, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1m))))
            .Bar(2000, 50000m, 50100m, 47400m, 50000m).Run();

        Assert.Equal(breach, Assert.Single(sim.Positions).IsClosed);
        if (breach)
        {
            Assert.Equal(47400m, Assert.Single(sim.Exchange.Liquidations).Price.Value);
            Assert.Equal(0m, sim.Balance(Currencies.USDT));
        }
        else
        {
            Assert.Empty(sim.Exchange.Liquidations);
        }
    }

    [Fact]
    public void Offsetting_hedges_keep_their_own_cost_and_both_margin_requirements()
    {
        using SimHarness sim = SimHarness.Perp(Thin with
        {
            StartingBalances = [new Money(6000m, Currencies.USDT)],
            OmsType = OmsType.Hedging,
        });
        sim.Quote(1000, 50000m, 50000m)
            .At(1100, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1m))))
            .Quote(2000, 51000m, 51000m)
            .At(2100, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Sell, sim.Qty(1m))))
            .Quote(3000, 50500m, 50500m).Run();

        Assert.Equal(2, sim.Positions.Count(p => p.IsOpen));
        Assert.Equal(0m, sim.Exchange.NetPosition(sim.Id));
        Assert.Equal(6000m, sim.Balance(Currencies.USDT));
        Assert.Equal(5050m, sim.Account.BalanceLocked(Currencies.USDT)!.Value.Amount);
        var reports = sim.Exchange.GenerateMassStatus().PositionReports;
        Assert.Equal(2, reports.Count);
        Assert.Equal(2, reports.Select(p => p.VenuePositionId).Distinct().Count());
    }

    [Fact]
    public void Reducing_a_selected_hedge_realizes_only_that_leg()
    {
        using SimHarness sim = SimHarness.Perp(Thin with
        {
            StartingBalances = [new Money(6000m, Currencies.USDT)],
            OmsType = OmsType.Hedging,
        });
        sim.Quote(1000, 50000m, 50000m)
            .At(1100, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1m))))
            .Quote(2000, 51000m, 51000m)
            .At(2100, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Sell, sim.Qty(1m))))
            .Quote(3000, 50500m, 50500m)
            .At(3100, s => s.Close(sim.Positions.Single(p => p.SignedQuantity > 0m)))
            .Quote(4000, 50500m, 50500m).Run();

        Assert.Equal(6500m, sim.Balance(Currencies.USDT));
        Assert.Equal(-1m, sim.Exchange.NetPosition(sim.Id));
        Assert.Equal(2550m, sim.Account.BalanceLocked(Currencies.USDT)!.Value.Amount);
        Assert.Equal(-1m, Assert.Single(sim.Positions, p => p.IsOpen).SignedQuantity);
    }

    [Fact]
    public void Separate_positions_liquidate_against_their_own_ids_and_sizes()
    {
        using SimHarness sim = SimHarness.Perp(Thin with { OmsType = OmsType.Hedging });
        sim.Quote(1000, 50000m, 50000m)
            .At(1100, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(.5m))))
            .At(1200, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(.5m))))
            .Quote(2100, 47400m, 47400m).Run();

        Assert.Equal(0m, sim.Exchange.NetPosition(sim.Id));
        Assert.Equal(2, sim.Positions.Count);
        Assert.All(sim.Positions, position =>
        {
            Assert.True(position.IsClosed);
            Assert.Equal(-1300m, position.RealizedPnl.Amount);
        });
        Assert.Equal(0m, sim.Balance(Currencies.USDT));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_margin_breach_cancels_orders_sharing_collateral_only(bool breach)
    {
        using SimHarness sim = SimHarness.Perp(Thin with
        {
            StartingBalances = [new Money(2600m, Currencies.USDT), new Money(1m, Currencies.BTC)],
        });
        var other = new CryptoPerpetual(new InstrumentSpec
        {
            Id = new MarketKey(new Symbol("ETHUSDT-PERP"), sim.Id.Venue),
            AssetClass = AssetClass.Crypto,
            InstrumentClass = InstrumentClass.Swap,
            QuoteCurrency = Currencies.USDT,
            BaseCurrency = Currencies.ETH,
            SettlementCurrency = Currencies.USDT,
            PricePrecision = 1,
            SizePrecision = 3,
            PriceIncrement = new Price(.1m, 1),
            SizeIncrement = new Quantity(.001m, 3),
            MarginInit = .05m,
            MarginMaint = .025m,
        });
        var inverse = TestInstruments.InversePerp();
        sim.Engine.AddInstrument(other);
        sim.Engine.AddInstrument(inverse);
        sim.Engine.AddData([Scripted.Quote(other, 1100, 1600m, 1600m), Scripted.Quote(inverse, 1200, 50000m, 50000m),
            Scripted.Quote(other, 3000, 1499m, 1500m)]);
        Order? bid = null;
        Order? otherCurrency = null;
        sim.Quote(1000, 50000m, 50000m)
            .At(1300, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1m))))
            .At(1400, s =>
            {
                bid = s.Submit(s.Orders.Limit(other.Id, OrderSide.Buy, other.MakeQuantity(.01m), other.MakePrice(1500m)));
                otherCurrency = s.Submit(s.Orders.Limit(inverse.Id, OrderSide.Buy, inverse.MakeQuantity(1m), inverse.MakePrice(44000m)));
            })
            .Quote(2000, breach ? 47400m : 49000m, breach ? 47400m : 49000m).Run();

        Assert.Equal(OrderStatus.Accepted, otherCurrency!.Status);
        Assert.Equal(breach ? OrderStatus.Canceled : OrderStatus.Filled, bid!.Status);
        Assert.Equal(breach ? 1 : 0, sim.Exchange.Liquidations.Count);
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_fill_triggered_by_a_mark_price_is_followed_by_a_margin_check(bool markCandle)
    {
        // 5 000 USDT. One BTC at 50 000 posts 2 500; a buy stop for 20 ETH at a 2 010 mark trigger holds 2 010.
        // BTC at 47 000: equity 2 000 against 1 175 maintenance. The ETH mark reaches 2 010 and the stop fills at
        // the 2 000 ask: maintenance becomes 1 175 + 0.025 x 2 000 x 20 = 2 175, above the 2 000 of equity, so the
        // venue has to step in then - not at a later price that may have recovered.
        using SimHarness sim = SimHarness.Perp(Thin with { StartingBalances = [new Money(5000m, Currencies.USDT)] });
        var other = new CryptoPerpetual(new InstrumentSpec
        {
            Id = new MarketKey(new Symbol("ETHUSDT-PERP"), sim.Id.Venue),
            AssetClass = AssetClass.Crypto,
            InstrumentClass = InstrumentClass.Swap,
            QuoteCurrency = Currencies.USDT,
            BaseCurrency = Currencies.ETH,
            SettlementCurrency = Currencies.USDT,
            PricePrecision = 1,
            SizePrecision = 3,
            PriceIncrement = new Price(.1m, 1),
            SizeIncrement = new Quantity(.001m, 3),
            MarginInit = .05m,
            MarginMaint = .025m,
        });
        sim.Engine.AddInstrument(other);
        sim.Engine.AddData([
            Scripted.Quote(other, 1100, 2000m, 2000m, 1_000m),
            new MarkPriceUpdate(other.Id, other.MakePrice(2000m), Scripted.Ms(1150), Scripted.Ms(1150)),
            markCandle
                ? Scripted.Bar(other, 2500, 2005m, 2010m, 2005m, 2010m) with
                {
                    CandleSeries = new CandleSeries(other.Id, new SamplingRule(1, SamplingMethod.Minute, PriceType.Mark)),
                }
                : new MarkPriceUpdate(other.Id, other.MakePrice(2010m), Scripted.Ms(2500), Scripted.Ms(2500)),
        ]);
        Order? entry = null;
        sim.Quote(1000, 50000m, 50000m)
            .At(1300, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1m))))
            .At(1400, s => entry = s.Submit(s.Orders.StopMarket(other.Id, OrderSide.Buy, other.MakeQuantity(20m),
                other.MakePrice(2010m), TriggerType.MarkPrice)))
            .Quote(2000, 47000m, 47000m)
            .Quote(3000, 49000m, 49000m).Run();

        Assert.Equal(Scripted.Ms(2500), sim.SingleFill(entry!).EventTime);
        Assert.NotEmpty(sim.Exchange.Liquidations);
        Assert.All(sim.Exchange.Liquidations, liquidation => Assert.Equal(Scripted.Ms(2500), liquidation.EventTime));
    }
}
