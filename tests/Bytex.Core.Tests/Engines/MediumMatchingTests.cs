using System.Runtime.Loader;
using Bytex.Core.Caching;
using Bytex.Core.Engines;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Tests.Support;
using Bytex.Core.Timing;

namespace Bytex.Core.Tests.Engines;

public sealed class MediumMatchingTests
{
    [Theory]
    [InlineData("minute,hour", "bid", "provider")]
    [InlineData("hour", "bid,ask", "provider")]
    [InlineData("hour", "bid", "provider,computed")]
    [InlineData("1", "last", "provider")]
    [InlineData("minute", "1", "provider")]
    [InlineData("hour", "bid", "1")]
    public void Issue2445_SeriesRequiresOneNamedTokenPerField(string method, string basis, string origin)
    {
        var valid = CandleSeries.Parse("bx-candle:v2/BINANCE/BTCUSDT/minute/1/last/provider");
        Assert.Equal(valid, CandleSeries.Parse(valid.ToString()));
        Assert.False(CandleSeries.TryParse($"bx-candle:v2/BINANCE/BTCUSDT/{method}/1/{basis}/{origin}", out _));
        if (origin == "provider")
        {
            Assert.Throws<FormatException>(() => SamplingRule.Parse($"bx-sampling:v2/{method}/1/{basis}"));
        }
    }

    [Theory]
    [InlineData(OrderSide.Buy, "1")]
    [InlineData(OrderSide.Buy, "3")]
    [InlineData(OrderSide.Sell, "3")]
    public void Issue2775_ExecutionSlippageUsesEachFillsOwnReference(OrderSide side, string second)
    {
        Order order = TestOrders.Market("s", TestIds.BtcUsdt, side, second == "1" ? "2" : "4");
        order.Apply(TestEvents.Submitted(order));
        order.Apply(TestEvents.Accepted(order, "venue"));
        order.Apply(TestEvents.Filled(order, "1", "1", side == OrderSide.Buy ? "105" : "95") with { FillReferencePrice = 100m });
        order.Apply(TestEvents.Filled(order, "2", second, side == OrderSide.Buy ? "205" : "195") with { FillReferencePrice = 200m });
        Assert.Equal(5m, order.Slippage);
        Assert.Equal(5m, OrderUnpacker.FromEvents(order.Events).Slippage);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Issue2777_RegisterBeforeOrAfterFirstLookupKeepsTheExplicitDefinition(bool warm)
    {
        // A collectible context isolates registry state and type initialization order.
        var context = new AssemblyLoadContext(null, isCollectible: true);
        try
        {
            var type = context.LoadFromAssemblyPath(typeof(Currency).Assembly.Location).GetType(typeof(Currency).FullName!, true)!;
            var find = type.GetMethod(nameof(Currency.Find))!;
            if (warm) { find.Invoke(null, ["USD"]); }
            var fiat = Enum.Parse(type.Assembly.GetType(typeof(CurrencyType).FullName!, true)!, "Fiat");
            var replacement = Activator.CreateInstance(type, ["USD", (byte)5, (ushort)840, "Custom Dollar", fiat])!;
            type.GetMethod(nameof(Currency.Register))!.Invoke(null, [replacement]);
            Assert.Same(replacement, find.Invoke(null, ["USD"]));
        }
        finally { context.Unload(); }
    }

    private static CandleSeries Minute => new(TestIds.BtcUsdt, new SamplingRule(1, SamplingMethod.Minute, PriceType.Last));
    private static Bar Candle(int index)
    {
        UnixNanos time = TestOrders.T0 + TimeSpan.FromMinutes(index);
        return new Bar(Minute, new Price(index + 98, 2), new Price(index + 101, 2), new Price(index + 97, 2),
            new Price(index + 100, 2), new Quantity(3, 3), time, time);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Issue2986_OnlyRequestedSeriesContributesToAClosedWindow(bool foreignFirst)
    {
        Bar expected = Candle(1);
        foreach (var foreign in new[] { Minute with { MarketKey = TestIds.EthUsdt }, Minute with { Source = CandleOrigin.Computed },
            Minute with { Spec = new SamplingRule(2, SamplingMethod.Minute, PriceType.Last) } })
        {
            Bar other = expected with { CandleSeries = foreign };
            Bar[] input = foreignFirst ? [other, expected] : [expected, other];
            Assert.Equal(expected, Assert.Single(BarWindow.Closed(input, Minute, null, null, expected.EventTime)));
            Assert.Empty(BarWindow.Closed([other], Minute, null, null, expected.EventTime));
        }
    }

    [Theory]
    [InlineData(SamplingMethod.TickImbalance, 2)]
    [InlineData(SamplingMethod.VolumeRuns, 5)]
    public void Issue3032_SourceBarsCarryFlowThroughTheClosingThreshold(SamplingMethod method, int step)
    {
        List<Bar> bars = [];
        var series = new CandleSeries(TestIds.BtcUsdt, new SamplingRule(step, method, PriceType.Last), CandleOrigin.Computed);
        BarAggregator aggregator = method == SamplingMethod.TickImbalance
            ? new ImbalanceBarAggregator(TestInstruments.BtcUsdt(), series, bars.Add, new TestClock())
            : new RunsBarAggregator(TestInstruments.BtcUsdt(), series, bars.Add, new TestClock());
        aggregator.HandleBar(Candle(1));
        Assert.Empty(bars);
        aggregator.HandleBar(Candle(2));
        var result = Assert.Single(bars);
        Assert.Equal((99m, 103m, 98m, 102m, 6m), (result.Open.Value, result.High.Value, result.Low.Value, result.Close.Value, result.Volume.Value));
        Assert.Equal(Candle(2).EventTime, result.EventTime);
        var time = Candle(3).EventTime;
        aggregator.HandleTradeTick(new TradeTick(TestIds.BtcUsdt, Price.Parse("101"), Quantity.Parse("1"),
            AggressorSide.Seller, new TradeId("trade"), time, time));
        Assert.Single(bars);
        if (aggregator is ImbalanceBarAggregator imbalance) { Assert.Equal(-1m, imbalance.Imbalance); }
        if (aggregator is RunsBarAggregator runs) { Assert.Equal((0m, 1m), (runs.Buys, runs.Sells)); }
    }

    [Fact]
    public void Issue3037_SnapshotUsesDedicatedMarkWithoutQuotesAndHonorsExplicitOverride()
    {
        RiskHarness h = new();
        var p = h.AddPosition(TestInstruments.BtcUsdt(), OrderSide.Buy, "2", "100");
        Assert.Null(h.Cache.SnapshotPosition(p).UnrealizedPnl);
        var time = p.TsLast + TimeSpan.FromSeconds(1);
        h.Cache.AddMarkPrice(new MarkPriceUpdate(p.MarketKey, Price.Parse("98.50"), time, time));
        var snapshot = h.Cache.SnapshotPosition(p);
        Assert.Equal(time, snapshot.TsSnapshot);
        Assert.Equal(98.5m, snapshot.MarkPrice?.Value);
        Assert.Equal(-3m, snapshot.UnrealizedPnl?.Amount);
        Assert.Equal(-3m, snapshot.TotalPnl.Amount);
        Assert.Equal(2m, h.Cache.SnapshotPosition(p, Price.Parse("101")).TotalPnl.Amount);
    }
}
