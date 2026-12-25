using Bytex.Core.Engines;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Tests.Support;
using Bytex.Core.Timing;

namespace Bytex.Core.Tests.Engines;

// Why: a value bar's step is an amount of traded value in the quote currency, so one contract is worth its
// multiplier times the price on a linear instrument and its multiplier in quote currency on an inverse one.
// Every expected count and volume below is worked out by hand from Instrument.NotionalValue, never from the
// aggregator being tested.
public class ValueFlowNotionalTests
{
    private static readonly MarketKey EsId = new(new Symbol("ESZ26"), new Venue("CME"));
    private static readonly MarketKey InverseId = new(new Symbol("BTCUSD-PERP"), TestIds.Bybit);

    /// <summary>$50 per point, so one contract at 5,000 is $250,000 of notional.</summary>
    private static FuturesContract EsFuture() => new(
        new InstrumentSpec
        {
            Id = EsId,
            AssetClass = AssetClass.Index,
            InstrumentClass = InstrumentClass.Future,
            BaseCurrency = Currencies.USD,
            QuoteCurrency = Currencies.USD,
            SettlementCurrency = Currencies.USD,
            PricePrecision = 2,
            SizePrecision = 2,
            PriceIncrement = new Price(0.25m, 2),
            SizeIncrement = new Quantity(0.01m, 2),
            Multiplier = new Quantity(50m, 0),
        },
        "ES",
        TestOrders.T0,
        TestOrders.T0.AddNanos(UnixNanos.NanosPerDay));

    /// <summary>One contract is <paramref name="multiplier"/> USD, settled in BTC.</summary>
    private static CryptoPerpetual InversePerp(decimal multiplier) => new(new InstrumentSpec
    {
        Id = InverseId,
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Swap,
        BaseCurrency = Currencies.BTC,
        QuoteCurrency = Currencies.USD,
        SettlementCurrency = Currencies.BTC,
        IsInverse = true,
        PricePrecision = 1,
        SizePrecision = 0,
        PriceIncrement = new Price(0.5m, 1),
        SizeIncrement = new Quantity(1m, 0),
        Multiplier = new Quantity(multiplier, 0),
    });

    private static TradeTick Trade(MarketKey id, Price price, Quantity size) =>
        new(id, price, size, AggressorSide.Buyer, new TradeId("T-1"), TestOrders.T0, TestOrders.T0);

    private static CandleSeries Series(MarketKey id, int step, SamplingMethod method) =>
        new(id, new SamplingRule(step, method, PriceType.Last), CandleOrigin.Computed);

    [Fact]
    public void Value_bar_weighs_contracts_by_the_multiplier_and_carries_the_remainder()
    {
        // One contract at 5,000 is 5,000 * 50 = $250,000: two full $100,000 bars of 0.4 contracts each and
        // $50,000 (0.2 contracts) carried in the open bar. A second contract adds $250,000, completing three
        // more bars: the carried 0.2 plus 0.2 of the new trade, then two full 0.4 bars.
        FuturesContract es = EsFuture();
        Assert.Equal(250_000m, es.NotionalValue(new Quantity(1m, 0), new Price(5_000m, 2)).Amount);

        List<Bar> bars = [];
        ValueBarAggregator aggregator = new(es, Series(EsId, 100_000, SamplingMethod.Value), bars.Add, new TestClock());

        aggregator.HandleTradeTick(Trade(EsId, new Price(5_000m, 2), new Quantity(1m, 0)));
        Assert.Equal([0.4m, 0.4m], bars.Select(b => b.Volume.Value));
        Assert.All(bars, b => Assert.Equal(new Price(5_000m, 2), b.Close));

        bars.Clear();
        aggregator.HandleTradeTick(Trade(EsId, new Price(5_000m, 2), new Quantity(1m, 0)));
        Assert.Equal([0.4m, 0.4m, 0.4m], bars.Select(b => b.Volume.Value));
        Assert.All(bars, b => Assert.Equal(new Price(5_000m, 2), b.Close));
    }

    [Fact]
    public void Value_bar_weighs_a_source_bar_by_the_multiplier_too()
    {
        // A source bar carrying one contract at 5,000 is the same $250,000 of value as a trade of that size.
        FuturesContract es = EsFuture();
        CandleSeries source = new(EsId, new SamplingRule(1, SamplingMethod.Tick, PriceType.Last), CandleOrigin.Provider);
        Bar bar = new(source, new Price(5_000m, 2), new Price(5_000m, 2), new Price(5_000m, 2), new Price(5_000m, 2),
            new Quantity(1m, 0), TestOrders.T0, TestOrders.T0);

        List<Bar> bars = [];
        ValueBarAggregator aggregator = new(es, Series(EsId, 100_000, SamplingMethod.Value), bars.Add, new TestClock());
        aggregator.HandleBar(bar);

        Assert.Equal([0.4m, 0.4m], bars.Select(b => b.Volume.Value));
        Assert.All(bars, b => Assert.Equal(new Price(5_000m, 2), b.Close));
    }

    [Fact]
    public void Value_bar_counts_an_inverse_contract_as_its_quote_face_value_not_its_price()
    {
        // 100 contracts of $1 each at 50,000 are $100 of quote notional, not 100 * 50,000 = $5,000,000.
        CryptoPerpetual inverse = InversePerp(1m);
        Assert.Equal(100m, inverse.NotionalValue(new Quantity(100m, 0), new Price(50_000m, 1), useQuoteForInverse: true).Amount);

        List<Bar> large = [];
        ValueBarAggregator noBars = new(inverse, Series(InverseId, 10_000, SamplingMethod.Value), large.Add, new TestClock());
        noBars.HandleTradeTick(Trade(InverseId, new Price(50_000m, 1), new Quantity(100m, 0)));
        Assert.Empty(large);

        List<Bar> exact = [];
        ValueBarAggregator oneBar = new(inverse, Series(InverseId, 100, SamplingMethod.Value), exact.Add, new TestClock());
        oneBar.HandleTradeTick(Trade(InverseId, new Price(50_000m, 1), new Quantity(100m, 0)));

        Bar bar = Assert.Single(exact);
        Assert.Equal(100m, bar.Volume.Value);
        Assert.Equal(new Price(50_000m, 1), bar.Close);
    }

    [Fact]
    public void Value_bar_uses_an_inverse_contracts_multiplier_as_its_face_value()
    {
        // Coin-margined contracts face 100 USD each: 2 contracts are $200 at any price, two $100 bars of 1 contract.
        CryptoPerpetual inverse = InversePerp(100m);
        Assert.Equal(200m, inverse.NotionalValue(new Quantity(2m, 0), new Price(50_000m, 1), useQuoteForInverse: true).Amount);

        List<Bar> bars = [];
        ValueBarAggregator aggregator = new(inverse, Series(InverseId, 100, SamplingMethod.Value), bars.Add, new TestClock());
        aggregator.HandleTradeTick(Trade(InverseId, new Price(50_000m, 1), new Quantity(2m, 0)));

        Assert.Equal([1m, 1m], bars.Select(b => b.Volume.Value));
    }

    [Fact]
    public void Value_imbalance_and_value_runs_weigh_flow_by_the_multiplier()
    {
        // One $250,000 buy is $250,000 of one-sided value, not 1 * 5,000 = $5,000. Against a $300,000 threshold
        // one trade is not enough; a second trade reaches $500,000 and closes one bar holding both contracts.
        FuturesContract es = EsFuture();
        List<Bar> imbalanceBars = [];
        List<Bar> runsBars = [];
        ImbalanceBarAggregator imbalance = new(es, Series(EsId, 300_000, SamplingMethod.ValueImbalance), imbalanceBars.Add, new TestClock());
        RunsBarAggregator runs = new(es, Series(EsId, 300_000, SamplingMethod.ValueRuns), runsBars.Add, new TestClock());
        TradeTick tick = Trade(EsId, new Price(5_000m, 2), new Quantity(1m, 0));

        imbalance.HandleTradeTick(tick);
        runs.HandleTradeTick(tick);
        Assert.Empty(imbalanceBars);
        Assert.Empty(runsBars);
        Assert.Equal(250_000m, imbalance.Imbalance);
        Assert.Equal(250_000m, runs.Buys);

        imbalance.HandleTradeTick(tick);
        runs.HandleTradeTick(tick);
        Assert.Equal(2m, Assert.Single(imbalanceBars).Volume.Value);
        Assert.Equal(2m, Assert.Single(runsBars).Volume.Value);
        Assert.Equal(0m, imbalance.Imbalance);
        Assert.Equal(0m, runs.Buys);
    }

    [Fact]
    public void Value_imbalance_and_value_runs_count_an_inverse_contract_at_its_quote_face_value()
    {
        // One $100 coin-margined contract at 50,000 is $100 of quote value, not 1 * 50,000 = $50,000 and not
        // 1 * 100 * 50,000 either: neither kind of bar may close against a $10,000 threshold.
        CryptoPerpetual inverse = InversePerp(100m);
        List<Bar> imbalanceBars = [];
        List<Bar> runsBars = [];
        ImbalanceBarAggregator imbalance = new(inverse, Series(InverseId, 10_000, SamplingMethod.ValueImbalance), imbalanceBars.Add, new TestClock());
        RunsBarAggregator runs = new(inverse, Series(InverseId, 10_000, SamplingMethod.ValueRuns), runsBars.Add, new TestClock());
        TradeTick tick = Trade(InverseId, new Price(50_000m, 1), new Quantity(1m, 0));

        imbalance.HandleTradeTick(tick);
        runs.HandleTradeTick(tick);

        Assert.Empty(imbalanceBars);
        Assert.Empty(runsBars);
        Assert.Equal(100m, imbalance.Imbalance);
        Assert.Equal(100m, runs.Buys);
    }
}
