using Bytex.Core.Engines;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Tests.Support;
using Bytex.Core.Timing;

namespace Bytex.Core.Tests.Engines;

// Why: bars drive most strategies, so OHLCV must be exact. Every expected bar below is worked out by hand
// from the input ticks; the instrument is BTC/USDT with 2 price decimals and 3 size decimals.
public class SamplingMethodTests
{
    private static UnixNanos At(int minutes, int seconds) => TestOrders.T0 + new TimeSpan(0, minutes, seconds);

    private static CandleSeries Type(string spec) => new(TestIds.BtcUsdt, SamplingRule.Parse(spec), CandleOrigin.Computed);

    private static TradeTick Trade(string price, string size, UnixNanos ts, int n = 0) =>
        new(TestIds.BtcUsdt, Price.Parse(price), Quantity.Parse(size), AggressorSide.Buyer, new TradeId($"T-{n}"), ts, ts);

    private static QuoteTick Quote(string bid, string ask, string bidSize, string askSize, UnixNanos ts) =>
        new(TestIds.BtcUsdt, Price.Parse(bid), Price.Parse(ask), Quantity.Parse(bidSize), Quantity.Parse(askSize), ts, ts);

    private static void AssertBar(Bar bar, string open, string high, string low, string close, string volume, UnixNanos eventTime)
    {
        Assert.Equal(Price.Parse(open), bar.Open);
        Assert.Equal(Price.Parse(high), bar.High);
        Assert.Equal(Price.Parse(low), bar.Low);
        Assert.Equal(Price.Parse(close), bar.Close);
        Assert.Equal(Quantity.Parse(volume), bar.Volume);
        Assert.Equal(eventTime, bar.EventTime);
    }

    [Fact]
    public void Split_trade_volume_rounds_after_accumulation()
    {
        List<Bar> bars = [];
        VolumeBarAggregator volume = new(TestInstruments.BtcUsdt(), Type("bx-sampling:v2/volume/10/last"), bars.Add, new TestClock());
        volume.HandleTradeTick(Trade("10", "9.500", At(0, 0)));
        volume.HandleTradeTick(Trade("10", "1", At(0, 1)));
        volume.HandleTradeTick(Trade("10", "9.500", At(0, 2)));
        Assert.Equal([10m, 10m], bars.Select(b => b.Volume.Value));
        bars.Clear();
        ValueBarAggregator value = new(TestInstruments.BtcUsdt(), Type("bx-sampling:v2/value/1000/last"), bars.Add, new TestClock());
        value.HandleTradeTick(Trade("3000", "0.500", At(0, 0)));
        value.HandleTradeTick(Trade("3000", "0.500", At(0, 1)));
        Assert.Equal([0.333m, 0.333m, 0.333m], bars.Select(b => b.Volume.Value));
        bars.Clear();
        value.HandleTradeTick(Trade("5000", "1", At(0, 2)));
        Assert.Equal(5, bars.Count);
        Assert.All(bars, b => Assert.Equal(0.2m, b.Volume.Value));
    }

    // A coin-margined contract worth 100 USD. At 60000, 600 contracts are exactly 1 BTC, but 100/60000 has no finite
    // decimal form: dividing before multiplying puts the total a hair above or below the threshold.
    private static CryptoPerpetual InverseContract() => new(new InstrumentSpec
    {
        Id = TestIds.BtcPerp, AssetClass = AssetClass.Crypto, InstrumentClass = InstrumentClass.Swap, IsInverse = true,
        BaseCurrency = Currencies.BTC, SettlementCurrency = Currencies.BTC, QuoteCurrency = Currencies.USD,
        Multiplier = new Quantity(100m, 0), PricePrecision = 1, SizePrecision = 0,
        PriceIncrement = Price.Parse("0.1"), SizeIncrement = Quantity.Parse("1"),
    });

    private static TradeTick InverseTrade(string price, string size, UnixNanos ts) =>
        new(TestIds.BtcPerp, Price.Parse(price), Quantity.Parse(size), AggressorSide.Buyer, new TradeId($"I-{ts.Value}"), ts, ts);

    [Theory]
    [InlineData("30000.0", "300")]
    [InlineData("60000.0", "600")]
    public void Inverse_value_bar_closes_on_exactly_its_threshold_and_carries_nothing_over(string price, string contracts)
    {
        List<Bar> bars = [];
        CandleSeries series = new(TestIds.BtcPerp, SamplingRule.Parse("bx-sampling:v2/value/1/last"), CandleOrigin.Computed);
        ValueBarAggregator aggregator = new(InverseContract(), series, bars.Add, new TestClock());

        aggregator.HandleTradeTick(InverseTrade(price, contracts, At(0, 0)));
        AssertBar(Assert.Single(bars), price, price, price, price, contracts, At(0, 0));

        bars.Clear();
        aggregator.HandleTradeTick(InverseTrade("120000.0", "1200", At(0, 1)));
        AssertBar(Assert.Single(bars), "120000.0", "120000.0", "120000.0", "120000.0", "1200", At(0, 1));
    }

    [Fact]
    public void Inverse_value_bar_closes_when_several_trades_add_up_to_its_threshold()
    {
        // Three trades of 100 contracts at 30000 are a third of a BTC each.
        List<Bar> bars = [];
        CandleSeries series = new(TestIds.BtcPerp, SamplingRule.Parse("bx-sampling:v2/value/1/last"), CandleOrigin.Computed);
        ValueBarAggregator aggregator = new(InverseContract(), series, bars.Add, new TestClock());

        for (int i = 0; i < 3; i++)
        {
            aggregator.HandleTradeTick(InverseTrade("30000.0", "100", At(0, i)));
        }

        AssertBar(Assert.Single(bars), "30000.0", "30000.0", "30000.0", "30000.0", "300", At(0, 2));
    }

    [Fact]
    public void Inverse_value_bar_built_from_a_provider_candle_closes_on_exactly_its_threshold()
    {
        List<Bar> bars = [];
        CandleSeries series = new(TestIds.BtcPerp, SamplingRule.Parse("bx-sampling:v2/value/1/last"), CandleOrigin.Computed);
        CandleSeries source = new(TestIds.BtcPerp, SamplingRule.Parse("bx-sampling:v2/minute/1/last"), CandleOrigin.Provider);
        ValueBarAggregator aggregator = new(InverseContract(), series, bars.Add, new TestClock());
        Price price = Price.Parse("30000.0");

        aggregator.HandleBar(new Bar(source, price, price, price, price, Quantity.Parse("300"), At(1, 0), At(1, 0)));

        AssertBar(Assert.Single(bars), "30000.0", "30000.0", "30000.0", "30000.0", "300", At(1, 0));
    }

    [Theory]
    [InlineData("bx-sampling:v2/valueimbalance/1/last")]
    [InlineData("bx-sampling:v2/valueruns/1/last")]
    public void Inverse_value_information_bar_closes_on_exactly_its_threshold(string spec)
    {
        List<Bar> bars = [];
        CandleSeries series = new(TestIds.BtcPerp, SamplingRule.Parse(spec), CandleOrigin.Computed);
        InformationBarAggregator aggregator = spec.Contains("imbalance", StringComparison.Ordinal)
            ? new ImbalanceBarAggregator(InverseContract(), series, bars.Add, new TestClock())
            : new RunsBarAggregator(InverseContract(), series, bars.Add, new TestClock());

        aggregator.HandleTradeTick(InverseTrade("30000.0", "300", At(0, 0)));

        AssertBar(Assert.Single(bars), "30000.0", "30000.0", "30000.0", "30000.0", "300", At(0, 0));
    }

    [Fact]
    public void Stopped_time_bars_forget_the_partially_built_window()
    {
        TestClock clock = new(At(0, 0));
        List<Bar> bars = [];
        TimeBarAggregator time = new(TestInstruments.BtcUsdt(), Type("bx-sampling:v2/minute/1/last"), bars.Add, clock);
        time.HandleTradeTick(Trade("55", "3", At(0, 10)));
        time.Stop();
        clock.AdvanceAndRun(At(1, 0));
        time.HandleTradeTick(Trade("99", "2", At(1, 10)));
        clock.AdvanceAndRun(At(2, 0));
        AssertBar(Assert.Single(bars), "99.00", "99.00", "99.00", "99.00", "2.000", At(2, 0));
    }

    [Fact]
    public void Provider_close_after_the_timer_finishes_its_own_window()
    {
        TestClock clock = new(At(0, 0));
        List<Bar> bars = [];
        TimeBarAggregator time = new(TestInstruments.BtcUsdt(), Type("bx-sampling:v2/minute/5/last"), bars.Add, clock);
        var source = Type("bx-sampling:v2/minute/1/last") with { Source = CandleOrigin.Provider };
        time.Start();
        for (int i = 1; i <= 10; i++)
        {
            clock.AdvanceAndRun(At(i, 0));
            Assert.Equal((i - 1) / 5, bars.Count);
            Price p = new(10 + i, 2);
            time.HandleBar(new Bar(source, p, p, p, p, Quantity.Parse("1"), At(i, 0), At(i, 1)));
        }

        AssertBar(bars[0], "11.00", "15.00", "11.00", "15.00", "5.000", At(5, 0));
        Assert.Equal(At(5, 1), bars[0].CreatedTime);
        AssertBar(bars[1], "16.00", "20.00", "16.00", "20.00", "5.000", At(10, 0));
    }

    [Fact]
    public void Withheld_partial_window_can_seed_the_next_empty_close()
    {
        TestClock clock = new(At(0, 10));
        List<Bar> bars = [];
        TimeBarAggregator time = new(TestInstruments.BtcUsdt(), Type("bx-sampling:v2/minute/1/last"), bars.Add, clock, true);
        time.HandleTradeTick(Trade("11", "2", At(0, 20)));
        clock.AdvanceAndRun(At(2, 0));
        Assert.Equal(1, time.Incomplete);
        AssertBar(Assert.Single(bars), "11.00", "11.00", "11.00", "11.00", "0.000", At(2, 0));
    }

    [Theory]
    [InlineData(SamplingMethod.Tick)]
    [InlineData(SamplingMethod.Volume)]
    [InlineData(SamplingMethod.Value)]
    public void Source_bars_preserve_ohlc_and_split_across_thresholds(SamplingMethod method)
    {
        List<Bar> bars = [];
        TestClock clock = new();
        var instrument = TestInstruments.BtcUsdt();
        var source = Type("bx-sampling:v2/minute/1/last") with { Source = CandleOrigin.Provider };
        var series = new CandleSeries(instrument.Id, new SamplingRule(2, method, PriceType.Last), CandleOrigin.Computed);
        BarAggregator aggregator = method switch
        {
            SamplingMethod.Tick => new TickBarAggregator(instrument, series, bars.Add, clock),
            SamplingMethod.Volume => new VolumeBarAggregator(instrument, series, bars.Add, clock),
            _ => new ValueBarAggregator(instrument, series, bars.Add, clock),
        };
        Bar bar = new(source, Price.Parse("3"), Price.Parse("4"), Price.Parse("1"), Price.Parse("2"),
            Quantity.Parse("3"), At(1, 0), At(1, 0));
        aggregator.HandleBar(bar);
        aggregator.HandleBar(bar with { EventTime = At(2, 0) });
        Assert.Equal(method == SamplingMethod.Tick ? 1 : method == SamplingMethod.Volume ? 3 : 6, bars.Count);
        Assert.Equal(6m, bars.Sum(b => b.Volume.Value));
        Assert.All(bars, b => Assert.Equal((3m, 4m, 1m, 2m), (b.Open.Value, b.High.Value, b.Low.Value, b.Close.Value)));
    }

    [Fact]
    public void Mid_candles_keep_half_ticks_across_all_prices()
    {
        List<Bar> bars = [];
        TickBarAggregator agg = new(TestInstruments.BtcUsdt(), Type("bx-sampling:v2/tick/2/mid"), bars.Add, new TestClock());
        agg.HandleQuoteTick(Quote("100.00", "100.01", "1", "2", At(0, 1)));
        agg.HandleQuoteTick(Quote("100.01", "100.02", "1", "2", At(0, 2)));
        AssertBar(Assert.Single(bars), "100.005", "100.015", "100.005", "100.015", "3.000", At(0, 2));
    }

    [Fact]
    public void Value_thresholds_preserve_zero_and_negative_trades()
    {
        List<Bar> bars = [];
        ValueBarAggregator value = new(TestInstruments.BtcUsdt(), Type("bx-sampling:v2/value/100/last"), bars.Add, new TestClock());
        value.HandleTradeTick(Trade("0", "2", At(0, 1)));
        value.HandleTradeTick(Trade("-50", "2", At(0, 2)));
        AssertBar(Assert.Single(bars), "0.00", "0.00", "-50.00", "-50.00", "4.000", At(0, 2));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Nested_ticks_start_a_fresh_threshold_before_the_handler_runs(bool volume)
    {
        List<Bar> bars = [];
        BarAggregator? agg = null;
        void Observe(Bar bar)
        {
            bars.Add(bar);
            if (bars.Count == 1)
            {
                agg!.HandleTradeTick(Trade("1", "1", At(0, 2)));
            }
        }

        var instrument = TestInstruments.BtcUsdt();
        agg = volume ? new VolumeBarAggregator(instrument, Type("bx-sampling:v2/volume/2/last"), Observe, new TestClock())
            : new ValueBarAggregator(instrument, Type("bx-sampling:v2/value/2/last"), Observe, new TestClock());
        agg.HandleTradeTick(Trade("1", "2", At(0, 1)));
        Assert.Single(bars);
        agg.HandleTradeTick(Trade("1", "1", At(0, 3)));
        Assert.Equal([2m, 2m], bars.Select(b => b.Volume.Value));
    }

    [Fact]
    public void A_zero_close_is_a_real_price_for_the_next_empty_window()
    {
        List<Bar> bars = [];
        TestClock clock = new(At(0, 0));
        TimeBarAggregator time = new(TestInstruments.BtcUsdt(), Type("bx-sampling:v2/minute/1/last"), bars.Add, clock, true);
        time.HandleTradeTick(Trade("0", "2", At(0, 1)));
        clock.AdvanceAndRun(At(2, 0));
        Assert.Equal([2m, 0m], bars.Select(b => b.Volume.Value));
        Assert.All(bars, b => Assert.Equal(0m, b.Close.Value));
    }

    [Fact]
    public void Weekly_boundaries_follow_utc_mondays()
    {
        List<Bar> bars = [];
        UnixNanos monday = new(4L * UnixNanos.NanosPerDay);
        TestClock clock = new(monday);
        TimeBarAggregator time = new(TestInstruments.BtcUsdt(), Type("bx-sampling:v2/week/1/last"), bars.Add, clock);
        time.HandleTradeTick(Trade("100", "1", monday));
        var end = monday.AddNanos(7L * UnixNanos.NanosPerDay);
        clock.AdvanceAndRun(end);
        Assert.Equal(end, Assert.Single(bars).EventTime);
    }

    [Fact]
    public void Timer_creation_times_remain_distinct_during_catchup()
    {
        List<Bar> bars = [];
        TestClock clock = new(At(0, 0));
        TimeBarAggregator time = new(TestInstruments.BtcUsdt(), Type("bx-sampling:v2/minute/1/last"), bars.Add, clock, true);
        time.HandleTradeTick(Trade("10", "1", At(0, 5)));
        clock.AdvanceAndRun(At(3, 30));
        Assert.Equal([At(1, 0), At(2, 0), At(3, 0)], bars.Select(b => b.CreatedTime));
    }

    [Fact]
    public void Mismatched_and_zero_threshold_rules_are_rejected_before_receiving_data()
    {
        var instrument = TestInstruments.BtcUsdt();
        TestClock clock = new();
        CandleSeries Rule(SamplingMethod method, int step = 1) => new(instrument.Id, new SamplingRule(step, method, PriceType.Last));
        Assert.Throws<ArgumentException>(() => new TickBarAggregator(instrument, Rule(SamplingMethod.Tick, 0), _ => { }, clock));
        Assert.Throws<ArgumentException>(() => new TickBarAggregator(instrument, Rule(SamplingMethod.Volume), _ => { }, clock));
        Assert.Throws<ArgumentException>(() => new VolumeBarAggregator(instrument, Rule(SamplingMethod.Value), _ => { }, clock));
        Assert.Throws<ArgumentException>(() => new ValueBarAggregator(instrument, Rule(SamplingMethod.Tick), _ => { }, clock));
        Assert.Throws<ArgumentException>(() => new ImbalanceBarAggregator(instrument, Rule(SamplingMethod.TickRuns), _ => { }, clock));
        Assert.Throws<ArgumentException>(() => new RunsBarAggregator(instrument, Rule(SamplingMethod.TickImbalance), _ => { }, clock));
    }

    [Fact]
    public void Tick_bar_closes_on_the_nth_tick_with_the_ohlcv_of_exactly_those_ticks()
    {
        List<Bar> bars = new();
        TestClock clock = new(At(0, 0));
        TickBarAggregator aggregator = new(TestInstruments.BtcUsdt(), Type("bx-sampling:v2/tick/3/last"), bars.Add, clock);

        aggregator.HandleTradeTick(Trade("100.00", "1.000", At(0, 1)));
        aggregator.HandleTradeTick(Trade("102.00", "2.000", At(0, 2)));
        Assert.Empty(bars);
        aggregator.HandleTradeTick(Trade("99.00", "3.000", At(0, 3)));

        Bar bar = Assert.Single(bars);
        AssertBar(bar, "100.00", "102.00", "99.00", "99.00", "6.000", At(0, 3));
        Assert.Equal(Type("bx-sampling:v2/tick/3/last"), bar.CandleSeries);
        Assert.Equal(At(0, 0), bar.CreatedTime);
    }

    [Fact]
    public void Tick_bar_starts_afresh_after_each_close()
    {
        List<Bar> bars = new();
        TickBarAggregator aggregator = new(TestInstruments.BtcUsdt(), Type("bx-sampling:v2/tick/2/last"), bars.Add, new TestClock());

        aggregator.HandleTradeTick(Trade("100.00", "1.000", At(0, 1)));
        aggregator.HandleTradeTick(Trade("101.00", "1.000", At(0, 2)));
        aggregator.HandleTradeTick(Trade("50.00", "0.500", At(0, 3)));
        aggregator.HandleTradeTick(Trade("51.00", "0.250", At(0, 4)));

        Assert.Equal(2, bars.Count);
        // The second bar must not remember the first bar's high of 101 or its volume.
        AssertBar(bars[1], "50.00", "51.00", "50.00", "51.00", "0.750", At(0, 4));
    }

    [Theory]
    [InlineData("BID", "100.00", "99.00", "2.000")] // bid prices 100.00 then 99.00, bid sizes 1 + 1
    [InlineData("ASK", "100.04", "99.04", "6.000")] // ask sizes 3 + 3
    [InlineData("MID", "100.02", "99.02", "4.000")] // (100.00 + 100.04) / 2; sizes (1 + 3) / 2 per quote
    public void Quote_bars_use_the_price_and_size_of_the_configured_price_type(string priceType, string open, string close, string volume)
    {
        List<Bar> bars = new();
        TickBarAggregator aggregator = new(TestInstruments.BtcUsdt(), Type($"bx-sampling:v2/tick/2/{priceType}"), bars.Add, new TestClock());

        aggregator.HandleQuoteTick(Quote("100.00", "100.04", "1.000", "3.000", At(0, 1)));
        aggregator.HandleQuoteTick(Quote("99.00", "99.04", "1.000", "3.000", At(0, 2)));

        AssertBar(Assert.Single(bars), open, open, close, close, volume, At(0, 2));
    }

    [Fact]
    public void Volume_bar_closes_when_the_step_is_reached_and_carries_the_excess_into_the_next_bar()
    {
        List<Bar> bars = new();
        VolumeBarAggregator aggregator = new(TestInstruments.BtcUsdt(), Type("bx-sampling:v2/volume/10/last"), bars.Add, new TestClock());

        aggregator.HandleTradeTick(Trade("100.00", "4.000", At(0, 1)));
        aggregator.HandleTradeTick(Trade("101.00", "3.000", At(0, 2)));
        aggregator.HandleTradeTick(Trade("99.00", "5.000", At(0, 3))); // 3 complete bar one, 2 start bar two
        aggregator.HandleTradeTick(Trade("102.00", "8.000", At(0, 4))); // 2 + 8 = 10 completes bar two

        Assert.Equal(2, bars.Count);
        AssertBar(bars[0], "100.00", "101.00", "99.00", "99.00", "10.000", At(0, 3));
        AssertBar(bars[1], "99.00", "102.00", "99.00", "102.00", "10.000", At(0, 4));
    }

    [Fact]
    public void Volume_bar_splits_one_large_trade_across_several_bars()
    {
        List<Bar> bars = new();
        VolumeBarAggregator aggregator = new(TestInstruments.BtcUsdt(), Type("bx-sampling:v2/volume/10/last"), bars.Add, new TestClock());

        aggregator.HandleTradeTick(Trade("100.00", "25.000", At(0, 1))); // 10 + 10 + 5 left over
        aggregator.HandleTradeTick(Trade("101.00", "5.000", At(0, 2))); // 5 + 5 = 10

        Assert.Equal(3, bars.Count);
        AssertBar(bars[0], "100.00", "100.00", "100.00", "100.00", "10.000", At(0, 1));
        AssertBar(bars[1], "100.00", "100.00", "100.00", "100.00", "10.000", At(0, 1));
        AssertBar(bars[2], "100.00", "101.00", "100.00", "101.00", "10.000", At(0, 2));
    }

    [Fact]
    public void Volume_bar_closes_on_a_trade_that_hits_the_step_exactly()
    {
        List<Bar> bars = new();
        VolumeBarAggregator aggregator = new(TestInstruments.BtcUsdt(), Type("bx-sampling:v2/volume/10/last"), bars.Add, new TestClock());

        aggregator.HandleTradeTick(Trade("100.00", "10.000", At(0, 1)));
        aggregator.HandleTradeTick(Trade("101.00", "9.999", At(0, 2)));

        AssertBar(Assert.Single(bars), "100.00", "100.00", "100.00", "100.00", "10.000", At(0, 1));
    }

    [Fact]
    public void Value_bar_closes_on_traded_value_and_splits_a_trade_by_value()
    {
        List<Bar> bars = new();
        ValueBarAggregator aggregator = new(TestInstruments.BtcUsdt(), Type("bx-sampling:v2/value/1000/last"), bars.Add, new TestClock());

        // 0.030 * 50,000 = 1,500: the first 1,000 (0.020) closes bar one, 500 (0.010) carries over.
        aggregator.HandleTradeTick(Trade("50000.00", "0.030", At(0, 1)));
        // 0.020 * 25,000 = 500: 500 + 500 = 1,000 closes bar two with volume 0.010 + 0.020.
        aggregator.HandleTradeTick(Trade("25000.00", "0.020", At(0, 2)));

        Assert.Equal(2, bars.Count);
        AssertBar(bars[0], "50000.00", "50000.00", "50000.00", "50000.00", "0.020", At(0, 1));
        AssertBar(bars[1], "50000.00", "50000.00", "25000.00", "25000.00", "0.030", At(0, 2));
    }

    [Fact]
    public void Value_bar_stays_open_below_the_step()
    {
        List<Bar> bars = new();
        ValueBarAggregator aggregator = new(TestInstruments.BtcUsdt(), Type("bx-sampling:v2/value/1000/last"), bars.Add, new TestClock());

        aggregator.HandleTradeTick(Trade("999.99", "1.000", At(0, 1)));

        Assert.Empty(bars);
    }

    [Fact]
    public void Time_bar_closes_on_the_interval_boundary_and_is_stamped_with_the_close_time()
    {
        List<Bar> bars = new();
        TestClock clock = new(At(0, 0));
        TimeBarAggregator aggregator = new(TestInstruments.BtcUsdt(), Type("bx-sampling:v2/minute/1/last"), bars.Add, clock);
        aggregator.Start();

        aggregator.HandleTradeTick(Trade("100.00", "1.000", At(0, 40)));
        aggregator.HandleTradeTick(Trade("101.50", "2.000", At(0, 50)));
        clock.AdvanceAndRun(At(0, 59));
        Assert.Empty(bars);
        clock.AdvanceAndRun(At(1, 0));

        Bar bar = Assert.Single(bars);
        AssertBar(bar, "100.00", "101.50", "100.00", "101.50", "3.000", At(1, 0));
        Assert.Equal(At(1, 0), bar.CreatedTime);
    }

    [Fact]
    public void Time_bar_can_be_stamped_with_the_interval_open_instead()
    {
        List<Bar> bars = new();
        TestClock clock = new(At(0, 0));
        TimeBarAggregator aggregator = new(TestInstruments.BtcUsdt(), Type("bx-sampling:v2/minute/1/last"), bars.Add, clock, timestampOnClose: false);
        aggregator.Start();

        aggregator.HandleTradeTick(Trade("100.00", "1.000", At(0, 40)));
        clock.AdvanceAndRun(At(1, 0));

        Assert.Equal(At(0, 0), Assert.Single(bars).EventTime);
    }

    [Fact]
    public void Time_bar_started_exactly_on_a_boundary_closes_one_full_interval_later()
    {
        List<Bar> bars = new();
        TestClock clock = new(At(1, 0));
        TimeBarAggregator aggregator = new(TestInstruments.BtcUsdt(), Type("bx-sampling:v2/minute/1/last"), bars.Add, clock);
        aggregator.Start();

        Assert.Equal(At(2, 0), clock.NextTime("bar-bx-candle:v2/BINANCE/BTCUSDT/minute/1/last/computed"));
    }

    [Fact]
    public void Time_bars_separate_ticks_by_interval()
    {
        List<Bar> bars = new();
        TestClock clock = new(At(0, 0));
        TimeBarAggregator aggregator = new(TestInstruments.BtcUsdt(), Type("bx-sampling:v2/minute/1/last"), bars.Add, clock);
        aggregator.Start();

        aggregator.HandleTradeTick(Trade("100.00", "1.000", At(0, 10)));
        clock.AdvanceAndRun(At(1, 0));
        aggregator.HandleTradeTick(Trade("105.00", "2.000", At(1, 10)));
        aggregator.HandleTradeTick(Trade("103.00", "2.000", At(1, 20)));
        clock.AdvanceAndRun(At(2, 0));

        Assert.Equal(2, bars.Count);
        AssertBar(bars[0], "100.00", "100.00", "100.00", "100.00", "1.000", At(1, 0));
        AssertBar(bars[1], "105.00", "105.00", "103.00", "103.00", "4.000", At(2, 0));
    }

    [Fact]
    public void Empty_intervals_produce_no_bars_by_default()
    {
        List<Bar> bars = new();
        TestClock clock = new(At(0, 0));
        TimeBarAggregator aggregator = new(TestInstruments.BtcUsdt(), Type("bx-sampling:v2/minute/1/last"), bars.Add, clock);
        aggregator.Start();
        aggregator.HandleTradeTick(Trade("100.00", "1.000", At(0, 10)));

        clock.AdvanceAndRun(At(3, 30)); // boundaries at 1:00, 2:00 and 3:00; only the first interval had a tick

        Assert.Equal(At(1, 0), Assert.Single(bars).EventTime);
    }

    [Fact]
    public void Empty_intervals_repeat_the_last_close_with_zero_volume_when_configured()
    {
        List<Bar> bars = new();
        TestClock clock = new(At(0, 0));
        TimeBarAggregator aggregator = new(TestInstruments.BtcUsdt(), Type("bx-sampling:v2/minute/1/last"), bars.Add, clock, buildWithNoUpdates: true);
        aggregator.Start();
        aggregator.HandleTradeTick(Trade("100.00", "1.000", At(0, 10)));
        aggregator.HandleTradeTick(Trade("101.00", "1.000", At(0, 20)));

        clock.AdvanceAndRun(At(3, 30));

        Assert.Equal(3, bars.Count);
        AssertBar(bars[1], "101.00", "101.00", "101.00", "101.00", "0.000", At(2, 0));
        AssertBar(bars[2], "101.00", "101.00", "101.00", "101.00", "0.000", At(3, 0));
    }

    [Fact]
    public void No_bar_is_invented_before_the_first_tick_even_when_empty_bars_are_enabled()
    {
        List<Bar> bars = new();
        TestClock clock = new(At(0, 0));
        TimeBarAggregator aggregator = new(TestInstruments.BtcUsdt(), Type("bx-sampling:v2/minute/1/last"), bars.Add, clock, buildWithNoUpdates: true);
        aggregator.Start();

        clock.AdvanceAndRun(At(5, 0));

        Assert.Empty(bars);
    }

    [Fact]
    public void Time_aggregator_starts_its_timer_on_the_first_tick_if_not_started_explicitly()
    {
        List<Bar> bars = new();
        TestClock clock = new(At(0, 0));
        TimeBarAggregator aggregator = new(TestInstruments.BtcUsdt(), Type("bx-sampling:v2/minute/1/last"), bars.Add, clock);

        aggregator.HandleTradeTick(Trade("100.00", "1.000", At(0, 30)));
        clock.AdvanceAndRun(At(1, 0));

        Assert.Single(bars);
    }

    // Why: a bar is a contract - open, high, low, close and volume over exactly the window its timestamp claims. An
    // aggregator that began watching after that window opened cannot honour it, and the bar it would publish is not a
    // smaller bar but a wrong one that nothing downstream can identify: an indicator warms on it, a strategy's first
    // decision is made on it, and the same bar fetched from history or streamed by the venue disagrees with it.
    //
    // It is not a resumption defect. It happened on every node start and every subscription that began mid-interval,
    // and resuming a node was simply the case that made somebody look. These three tests pin the rule that replaced
    // it: watched the whole window, or not published.
    [Fact]
    public void A_window_that_opened_before_this_aggregator_started_is_not_published()
    {
        List<Bar> bars = new();
        TestClock clock = new(At(0, 30));
        TimeBarAggregator aggregator = new(TestInstruments.BtcUsdt(), Type("bx-sampling:v2/minute/1/last"), bars.Add, clock);
        aggregator.Start();

        aggregator.HandleTradeTick(Trade("100.00", "1.000", At(0, 40)));
        aggregator.HandleTradeTick(Trade("101.50", "2.000", At(0, 50)));
        clock.AdvanceAndRun(At(1, 0));

        Assert.Empty(bars);
        Assert.Equal(1, aggregator.Incomplete);
    }

    [Fact]
    public void The_next_whole_window_is_published_as_usual()
    {
        // The suppression costs exactly one window, and the aggregator is in its ordinary state afterwards - the
        // ticks from the partial window do not leak into the next bar's open, high, low or volume.
        List<Bar> bars = new();
        TestClock clock = new(At(0, 30));
        TimeBarAggregator aggregator = new(TestInstruments.BtcUsdt(), Type("bx-sampling:v2/minute/1/last"), bars.Add, clock);
        aggregator.Start();

        aggregator.HandleTradeTick(Trade("999.00", "9.000", At(0, 40)));
        clock.AdvanceAndRun(At(1, 0));
        aggregator.HandleTradeTick(Trade("100.00", "1.000", At(1, 10)));
        aggregator.HandleTradeTick(Trade("101.50", "2.000", At(1, 50)));
        clock.AdvanceAndRun(At(2, 0));

        Bar bar = Assert.Single(bars);
        AssertBar(bar, "100.00", "101.50", "100.00", "101.50", "3.000", At(2, 0));
        Assert.Equal(1, aggregator.Incomplete);
    }

    [Fact]
    public void An_aggregator_started_on_a_boundary_suppresses_nothing()
    {
        // The rule must cost nothing in the ordinary case, or it would be trading one silent wrongness for a silent
        // gap.
        List<Bar> bars = new();
        TestClock clock = new(At(0, 0));
        TimeBarAggregator aggregator = new(TestInstruments.BtcUsdt(), Type("bx-sampling:v2/minute/1/last"), bars.Add, clock);
        aggregator.Start();

        aggregator.HandleTradeTick(Trade("100.00", "1.000", At(0, 40)));
        clock.AdvanceAndRun(At(1, 0));

        Assert.Single(bars);
        Assert.Equal(0, aggregator.Incomplete);
    }

    [Fact]
    public void Stop_cancels_the_timer_so_no_further_bars_are_emitted()
    {
        List<Bar> bars = new();
        TestClock clock = new(At(0, 0));
        TimeBarAggregator aggregator = new(TestInstruments.BtcUsdt(), Type("bx-sampling:v2/minute/1/last"), bars.Add, clock);
        aggregator.Start();
        aggregator.HandleTradeTick(Trade("100.00", "1.000", At(0, 10)));

        aggregator.Stop();
        clock.AdvanceAndRun(At(2, 0));

        Assert.Equal(0, clock.TimerCount);
        Assert.Empty(bars);
    }

    [Fact]
    public void Time_aggregator_composes_smaller_bars_into_a_larger_bar()
    {
        List<Bar> bars = new();
        TestClock clock = new(At(0, 0));
        TimeBarAggregator aggregator = new(TestInstruments.BtcUsdt(), Type("bx-sampling:v2/minute/5/last"), bars.Add, clock);
        CandleSeries oneMinute = CandleSeries.Parse("bx-candle:v2/BINANCE/BTCUSDT/minute/1/last/provider");
        (string O, string H, string L, string C, string V)[] minutes =
        [
            ("100.00", "101.00", "99.50", "100.50", "1.000"),
            ("100.50", "103.00", "100.25", "102.00", "2.000"),
            ("102.00", "102.50", "98.00", "98.50", "3.000"),
            ("98.50", "99.00", "98.25", "98.75", "4.000"),
            ("98.75", "100.00", "98.50", "99.25", "5.000"),
        ];

        for (int i = 0; i < minutes.Length; i++)
        {
            (string o, string hi, string lo, string c, string v) = minutes[i];
            aggregator.HandleBar(new Bar(oneMinute, Price.Parse(o), Price.Parse(hi), Price.Parse(lo), Price.Parse(c), Quantity.Parse(v), At(i + 1, 0), At(i + 1, 0)));
        }

        clock.AdvanceAndRun(At(5, 0));

        // open of the first, highest high, lowest low, close of the last, 1+2+3+4+5 volume
        AssertBar(Assert.Single(bars), "100.00", "103.00", "98.00", "99.25", "15.000", At(5, 0));
    }

    [Fact]
    public void Time_aggregator_refuses_a_specification_that_is_not_time_based()
    {
        Assert.Throws<ArgumentException>(() => new TimeBarAggregator(TestInstruments.BtcUsdt(), Type("bx-sampling:v2/tick/100/last"), _ => { }, new TestClock()));
    }

    [Fact]
    public void Bar_builder_reports_nothing_to_build_until_it_has_seen_a_price()
    {
        BarBuilder builder = new(Type("bx-sampling:v2/minute/1/last"), 2, 3);

        Assert.False(builder.IsInitialized);
        builder.Update(Price.Parse("100.00"), Quantity.Parse("1.000"), At(0, 1));

        Assert.True(builder.IsInitialized);
        Assert.Equal(1, builder.Count);
        Assert.Equal(At(0, 1), builder.TsLast);
    }
}
