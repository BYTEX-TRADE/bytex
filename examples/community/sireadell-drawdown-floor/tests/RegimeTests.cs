using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Instruments;
using Bytex.Examples;
using Sireadell.DrawdownFloor.Tool;

namespace Sireadell.DrawdownFloor.Tests;

// The robustness catalogs are only as good as the claim that they come from the Engine's own generator.
public sealed class RegimeTests
{
    [Fact]
    public void Up_seed_7_is_the_sample_catalog_the_README_runs_on()
    {
        CurrencyPair pair = TestData.BtcUsdt();
        CandleSeries series = new(pair.Id, new SamplingRule(1, SamplingMethod.Minute, PriceType.Last));
        IReadOnlyList<Bar> sample = TestData.RandomWalkBars(pair, series, 5_000);
        IReadOnlyList<Bar> up = Regimes.Make("UP", 7, 20_000);

        for (int i = 0; i < sample.Count; i++)
        {
            Assert.Equal(sample[i].Open, up[i].Open);
            Assert.Equal(sample[i].Close, up[i].Close);
            Assert.Equal(sample[i].High, up[i].High);
            Assert.Equal(sample[i].Low, up[i].Low);
            Assert.Equal(sample[i].EventTime, up[i].EventTime);
        }
    }

    [Theory]
    [InlineData("UP")]
    [InlineData("FLAT")]
    [InlineData("DOWN")]
    public void Every_candle_is_a_valid_candle_and_each_opens_where_the_last_closed_or_within_the_flattening_step(string regime)
    {
        IReadOnlyList<Bar> bars = Regimes.Make(regime, 3, 5_000);
        for (int i = 0; i < bars.Count; i++)
        {
            Bar bar = bars[i];
            Assert.True(bar.High.Value >= Math.Max(bar.Open.Value, bar.Close.Value));
            Assert.True(bar.Low.Value <= Math.Min(bar.Open.Value, bar.Close.Value));
            if (i > 0)
            {
                decimal step = Math.Abs(bar.Open.Value - bars[i - 1].Close.Value) / bars[i - 1].Close.Value;
                Assert.True(step <= 0.00005m, $"{regime} bar {i} opens {step:P4} from the previous close");
            }
        }
    }

    [Fact]
    public void Down_is_up_played_backwards()
    {
        IReadOnlyList<Bar> up = Regimes.Make("UP", 5, 3_000);
        IReadOnlyList<Bar> down = Regimes.Make("DOWN", 5, 3_000);
        decimal factor = Regimes.StartPrice / up[^1].Close.Value;

        Assert.Equal(Regimes.StartPrice, down[0].Open.Value);
        for (int i = 0; i < down.Count; i++)
        {
            Bar source = up[up.Count - 1 - i];
            Assert.Equal(Math.Round(source.Open.Value * factor, 2), down[i].Close.Value);
            Assert.Equal(Math.Round(source.High.Value * factor, 2), down[i].High.Value);
        }
    }

    [Fact]
    public void Flattening_removes_the_generators_drift_and_reversing_turns_it_around()
    {
        // Mean close-to-close change over ten seeds of 20,000 candles: the generator's drift is +0.004 %. Flattening
        // takes it out between candles rather than inside them, so the change is measured from close to close.
        static decimal Drift(string regime) => Enumerable.Range(1, 10)
            .Select(seed => Regimes.Make(regime, seed, 20_000))
            .Average(bars => Enumerable.Range(1, bars.Count - 1).Average(i => (bars[i].Close.Value / bars[i - 1].Close.Value) - 1m));

        Assert.InRange(Drift("UP"), 0.000030m, 0.000050m);
        Assert.InRange(Drift("FLAT"), -0.000010m, 0.000010m);
        Assert.InRange(Drift("DOWN"), -0.000050m, -0.000030m);
    }
}

public sealed class BinanceArchiveTests
{
    [Fact]
    public void A_kline_in_milliseconds_is_stamped_at_the_end_of_its_hour()
    {
        Bytex.Core.Model.Instruments.CurrencyPair pair = Binance.Pair();
        CandleSeries series = new(pair.Id, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last));

        // 2018-01-01 00:00 UTC, as Binance writes it until the end of 2024.
        Bar? bar = Binance.Parse("1514764800000,13715.65000000,13715.65000000,13400.01000000,13529.01000000,443.35619900,1514768399999,6.0e6,5228,228.0,3.1e6,0", pair, series);

        Assert.NotNull(bar);
        Assert.Equal(1_514_768_400_000_000_000L, bar!.Value.EventTime.Value);   // 01:00, the end of the hour
        Assert.Equal(13_529.01m, bar.Value.Close.Value);
        Assert.Equal(443.35619m, bar.Value.Volume.Value);                      // the 0.00001 lot
    }

    [Fact]
    public void A_kline_in_microseconds_reads_the_same_instant()
    {
        Bytex.Core.Model.Instruments.CurrencyPair pair = Binance.Pair();
        CandleSeries series = new(pair.Id, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last));

        // 2025-01-01 00:00 UTC, as Binance writes it from 2025.
        Bar? bar = Binance.Parse("1735689600000000,93576.00,94000.00,93500.00,93900.00,12.5,1735693199999999,0,0,0,0,0", pair, series);

        Assert.Equal(1_735_693_200_000_000_000L, bar!.Value.EventTime.Value);
    }

    [Fact]
    public void A_header_line_is_not_a_candle() =>
        Assert.Null(Binance.Parse("open_time,open,high,low,close,volume,close_time", Binance.Pair(), new CandleSeries(Binance.Pair().Id, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last))));
}
