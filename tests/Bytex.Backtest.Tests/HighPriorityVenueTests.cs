using Bytex.Backtest.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Data;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;

namespace Bytex.Backtest.Tests;

public sealed class HighPriorityVenueTests
{
    private static SimOptions Wallet(decimal cash) => new()
    {
        BypassRisk = true,
        StartingBalances = [new Money(cash, Currencies.USDT)],
        FeeModel = new PercentFeeModel(0),
    };

    [Fact]
    public void Issue2873_UnmatchedHedgeCannotOpenOrReverseExposure()
    {
        using var sim = SimHarness.Perp(Wallet(5m) with { OmsType = OmsType.Hedging });
        Order? unmatched = null, targeted = null;
        sim.Quote(100, 100, 100)
            .At(200, s => unmatched = s.Submit(s.Orders.Market(sim.Id, OrderSide.Sell, sim.Qty(3), reduceOnly: true)))
            .At(300, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1))))
            .At(400, s => targeted = s.Submit(s.Orders.Market(sim.Id, OrderSide.Sell, sim.Qty(2), reduceOnly: true),
                Assert.Single(s.Store.PositionsOpen()).Id))
            .Quote(500, 100, 100).Run();

        Assert.Equal(0m, unmatched!.FilledQuantity.Value);
        Assert.True(unmatched.IsClosed);
        Assert.Equal(1m, targeted!.FilledQuantity.Value);
        Assert.True(targeted.IsClosed);
        Assert.Empty(sim.Exchange.GenerateMassStatus().PositionReports);
    }

    [Theory]
    [InlineData(OmsType.Hedging)]
    [InlineData(OmsType.Netting)]
    public void Issue2873_StaleTargetCannotCreateExposureWithActiveRisk(OmsType mode)
    {
        using var sim = SimHarness.Perp(Wallet(5m) with { OmsType = mode, BypassRisk = false });
        Order? stale = null;
        sim.Quote(100, 100, 100)
            .At(200, s => stale = s.Submit(s.Orders.Market(sim.Id, OrderSide.Sell,
                sim.Qty(3), reduceOnly: true), new PositionId("missing-leg")))
            .Quote(300, 100, 100).Run();
        Assert.True(stale!.IsClosed);
        Assert.Empty(sim.Fills(stale));
        Assert.Empty(sim.Exchange.GenerateMassStatus().PositionReports);
        Assert.Equal(5m, sim.Balance(Currencies.USDT));
    }

    [Fact]
    public void Issue2873_RestingExitCannotOutliveItsHedge()
    {
        using var sim = SimHarness.Perp(Wallet(10m) with { OmsType = OmsType.Hedging });
        Order? resting = null;
        sim.Quote(100, 100, 100)
            .At(200, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1))))
            .At(300, s => resting = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Sell, sim.Qty(1), sim.Px(110), reduceOnly: true),
                Assert.Single(s.Store.PositionsOpen()).Id))
            .At(400, s => s.Close(Assert.Single(s.Store.PositionsOpen())))
            .Quote(500, 110, 110).Run();
        Assert.Empty(sim.Fills(resting!));
        Assert.True(resting!.IsClosed);
        Assert.Empty(sim.Exchange.GenerateMassStatus().PositionReports);
    }

    [Fact]
    public void Issue2875_IndependentOrdersCannotShareClosingCapacity()
    {
        using var sim = SimHarness.Perp(Wallet(5m));
        Order? first = null, second = null, retry = null;
        Order Offer(ScriptedStrategy s) => s.Submit(s.Orders.Limit(sim.Id, OrderSide.Sell, sim.Qty(1), sim.Px(110)));
        sim.Quote(100, 100, 100)
            .At(200, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1))))
            .At(300, s => first = Offer(s))
            .At(400, s => second = Offer(s))
            .At(500, s => s.Cancel(first!))
            .At(600, s => retry = Offer(s))
            .Quote(700, 100, 100).Run();

        Assert.Equal(OrderStatus.Canceled, first!.Status);
        Assert.Equal(OrderStatus.Rejected, second!.Status);
        Assert.Equal(OrderStatus.Accepted, retry!.Status);
    }

    [Theory]
    [InlineData(TimeInForce.Gtc, 1)]
    [InlineData(TimeInForce.Fok, 0)]
    public void Issue2438_BookWalkCannotOverdrawTheQuoteWallet(TimeInForce tif, int expected)
    {
        using var sim = SimHarness.Spot(Wallet(210) with { LiveBook = true });
        Order? order = null;
        sim.Book(100, 99, 100, 1).Book(150, 98, 130, 1)
            .At(200, s => order = s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(2), tif)))
            .Quote(300, 99, 100).Run();

        Assert.Equal((decimal)expected, order!.FilledQuantity.Value);
        Assert.Equal(OrderStatus.Canceled, order.Status);
        Assert.Equal(210m - 100m * expected, sim.Balance(Currencies.USDT));
        Assert.Equal(0m, sim.Account.BalanceLocked(Currencies.USDT)?.Amount);
    }

    [Theory]
    [InlineData(100, 0)]
    [InlineData(105, 0)]
    [InlineData(105, 1)]
    [InlineData(110, 1)]
    [InlineData(112, 1)]
    public void Issue2885_AdverseExecutionAndFeesMustFitCash(int wallet, int feePercent)
    {
        using var sim = SimHarness.Spot(Wallet(wallet) with { FeeModel = new PercentFeeModel(feePercent / 100m) });
        Order? order = null;
        sim.Bar(100, 100, 110, 99, 100)
            .At(200, s => order = s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1))))
            .Bar(300, 100, 100, 100, 100).Run();

        decimal spent = sim.Fills(order!).Sum(f => f.LastQty.Value * f.LastPx.Value + f.Commission.Amount);
        Assert.Equal(wallet - spent, sim.Balance(Currencies.USDT));
        Assert.True(sim.Balance(Currencies.USDT) >= 0);
        Assert.Equal(wallet >= 105m * (1m + feePercent / 100m) ? 1m : 0m, order!.FilledQuantity.Value);
    }

    [Theory]
    [InlineData(ContingencyType.Oco)]
    [InlineData(ContingencyType.Ouo)]
    public void Issue3172_LinkedFractionalExitCannotSellMoreThanInventory(ContingencyType link)
    {
        using var sim = SimHarness.Spot(Wallet(100) with { StartingBalances = [new Money(1, Currencies.BTC)] });
        OrderList? pair = null;
        sim.Quote(100, 100, 101).At(200, s => pair = s.SubmitList(
            Contingent.SellExitPair(s, sim.Id, new Quantity(1, 0), sim.Px(110), sim.Px(90), link)))
            .Quote(300, 110, 111, .25m).Quote(400, 89, 90, 2).Run();
        Assert.Equal(.25m, pair!.First.FilledQuantity.Value);
        Assert.Equal(.75m, pair.Orders[1].FilledQuantity.Value);
        Assert.Equal(0m, sim.Balance(Currencies.BTC));
    }

    [Theory]
    [InlineData(OrderSide.Buy, 10)]
    [InlineData(OrderSide.Sell, 5)]
    public void Issue3223_FractionalExposureCountsAgainstWholeUnitOrders(OrderSide side, int required)
    {
        using var sim = SimHarness.Perp(Wallet(50) with { MarginModel = new TieredMarginModel([new MarginTier(0, .1m, .05m)]) });
        sim.Quote(100, 100, 100).At(200, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(.5m))))
            .At(300, s => s.Submit(s.Orders.Limit(sim.Id, side, new Quantity(1, 0), sim.Px(side == OrderSide.Buy ? 99 : 101))))
            .Quote(400, 100, 100).Run();
        Assert.Equal(5m + required * (side == OrderSide.Buy ? .99m : 1.01m), sim.Account.BalanceLocked(Currencies.USDT)?.Amount);
    }

    [Fact]
    public void Issue3223_ModifyPreviewKeepsFractionalRemainder()
    {
        using var sim = SimHarness.Perp(Wallet(5));
        Order? order = null;
        sim.Quote(100, 100, 100, .5m).At(200, s => order = s.Submit(
            s.Orders.Limit(sim.Id, OrderSide.Buy, new Quantity(1, 0), sim.Px(100))))
            .At(300, s => s.Modify(order!, price: sim.Px(110))).Quote(400, 99, 120).Run();
        Assert.Equal(.5m, order!.FilledQuantity.Value);
        Assert.Contains(order.Events, e => e is OrderModifyRejected);
        Assert.Equal(100m, order.Price!.Value.Value);
    }

    [Theory]
    [InlineData("quote")]
    [InlineData("trade")]
    [InlineData("bar")]
    public void Issue2456_DelayedMatchUsesAvailabilityTime(string stream)
    {
        using var sim = SimHarness.Spot(Wallet(200));
        Order? order = null;
        var source = Scripted.Ms(150);
        var receipt = Scripted.Ms(300);
        var px = sim.Px(89);
        var qty = sim.Qty(100);
        IData delayed = stream switch
        {
            "quote" => new QuoteTick(sim.Id, px, px, qty, qty, source, receipt),
            "trade" => new TradeTick(sim.Id, px, qty, AggressorSide.Seller, new TradeId("D"), source, receipt),
            _ => new Bar(Scripted.MinuteBars(sim.Instrument), px, px, px, px, qty, source, receipt),
        };
        sim.Quote(100, 100, 101).At(200, s => order = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1), sim.Px(90))));
        sim.Engine.AddData([delayed]);
        sim.Run();
        var fill = sim.SingleFill(order!);
        Assert.Equal(receipt, fill.EventTime);
        Assert.True(fill.EventTime >= order!.Events.OfType<OrderAccepted>().Single().EventTime);
    }

    [Theory]
    [InlineData(499999, 9999.995)]
    [InlineData(500000, 50000)]
    public void Issue3133_MarginTierUsesExactCombinedNotional(int firstTicks, double expected)
    {
        using var sim = SimHarness.Perp(Wallet(60000) with
        {
            MarginModel = new TieredMarginModel([new MarginTier(0, .1m, .05m), new MarginTier(100000, .5m, .25m)]),
        });
        sim.Quote(100, firstTicks / 10m, firstTicks / 10m)
            .At(200, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(.5m))))
            .Quote(300, 50000m, 50000m)
            .At(400, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1.5m))))
            .Quote(500, 50000m, 50000m).Run();

        Assert.Equal(2m, sim.Exchange.NetPosition(sim.Id));
        Assert.Equal((decimal)expected, sim.Account.BalanceLocked(Currencies.USDT)?.Amount);
    }

    [Fact]
    public void Issue2667_SimultaneousLiquidationsAreUniqueAcrossVenues()
    {
        using var sim = SimHarness.Perp(Wallet(2600));
        var alt = TestInstruments.Perp(TestInstruments.Alt);
        sim.Engine.AddInstrument(alt);
        var venue = sim.Engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = alt.Venue, AccountType = AccountType.Margin,
            StartingBalances = [new Money(2600m, Currencies.USDT)], DefaultLeverage = 20,
            FeeModel = new PercentFeeModel(0),
        });
        sim.Engine.AddData([Scripted.Quote(alt, 1000, 50000, 50000), Scripted.Quote(alt, 2000, 47400, 47400)]);
        sim.Quote(1000, 50000, 50000).At(1500, s =>
        {
            s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1)));
            s.Submit(s.Orders.Market(alt.Id, OrderSide.Buy, sim.Qty(1)));
        }).Quote(2000, 47400, 47400).Quote(3000, 47400, 47400).Run();
        Assert.Equal(Assert.Single(sim.Exchange.Liquidations).EventTime, Assert.Single(venue.Liquidations).EventTime);
        var closes = sim.Engine.Cache.Orders().Where(o => o.Tags?.Contains(SimulatedExchange.LiquidationTag) == true).ToArray();
        Assert.Equal(2, closes.Select(o => o.ClientOrderId).Distinct().Count());
        Assert.All(closes, o => Assert.Equal(OrderStatus.Filled, o.Status));
        Assert.Empty(sim.Engine.Cache.PositionsOpen());
    }

    [Theory]
    [InlineData(null)]
    [InlineData(1)]
    public async Task Issue3044_BtcFeeComesFromTheCatalogProvidingBtcData(int? chunk)
    {
        var temp = Directory.CreateTempSubdirectory("bytex-market-source-");
        try
        {
            string first = Path.Combine(temp.FullName, "eth"), second = Path.Combine(temp.FullName, "btc");
            var eth = TestInstruments.EthSpot();
            var btc = TestInstruments.Spot();
            var stale = InstrumentJson.Deserialize(InstrumentJson.Serialize(btc).Replace("0.002", "0.009", StringComparison.Ordinal));
            Assert.NotEqual(btc.TakerFee, stale.TakerFee);
            var ethStore = new MarketArchive(first);
            var btcStore = new MarketArchive(second);
            await ethStore.WriteInstrumentsAsync([eth, stale]);
            await btcStore.WriteInstrumentsAsync([btc]);
            await ethStore.WriteQuoteTicksAsync([Scripted.Quote(eth, 100, 1, 2)]);
            await btcStore.WriteBarsAsync([Scripted.Bar(btc, 100, 100, 100, 100, 100)]);
            var quotes = new BacktestDataConfig { CatalogPath = first, DataKind = "quotes", MarketKey = eth.Id };
            var bars = new BacktestDataConfig { CatalogPath = second, DataKind = "bars", CandleSeries = Scripted.MinuteBars(btc) };
            foreach (bool reversed in new[] { false, true })
            {
                var run = new BacktestRunConfig
                {
                    ChunkSize = chunk, Data = reversed ? [bars, quotes] : [quotes, bars],
                    Venues = [new BacktestVenueConfig { Venue = "SIM", StartingBalances = ["10000 USDT"] }],
                };
                using var engine = await new BacktestNode().BuildEngineAsync(run);
                var actual = engine.Cache.Instrument(btc.Id)!;
                Assert.Equal(btc.TakerFee, actual.TakerFee);
                using var sim = SimHarness.For(actual, new SimOptions());
                Order? buy = null;
                sim.Quote(100, 99, 100).At(200, s => buy = s.Submit(s.Orders.Market(btc.Id, OrderSide.Buy, sim.Qty(1))))
                    .Quote(300, 99, 100).Run();
                Assert.Equal(.2m, sim.SingleFill(buy!).Commission.Amount);
            }
        }
        finally { temp.Delete(true); }
    }
}
