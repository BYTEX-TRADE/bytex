using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Schaff trend cycle: stochastic(cycle) of the MACD(fast, slow) line, EMA-smoothed,
// then stochastic(cycle) of that, EMA-smoothed again. The MACD line enters the first
// window only once both EMAs are initialized. A flat window carries the previous
// stochastic reading, or 50 before the first one.
public class SchaffTrendCycleTests
{
    [Fact]
    public void Constant_price_reads_neutral()
    {
        SchaffTrendCycle stc = new();
        for (int i = 0; i < 200; i++)
        {
            stc.UpdateRaw(100m);
        }

        Assert.True(stc.IsInitialized);
        Check.Close(0m, stc.Macd);
        Check.Close(50m, stc.Value);
    }

    [Fact]
    public void It_initializes_on_the_seventieth_bar_with_the_defaults()
    {
        // Slow EMA 50, +9 to fill the first cycle window, +9 for the second,
        // +2 for the final EMA(3) to initialize.
        SchaffTrendCycle stc = new();
        int first = -1;
        decimal[] closes = SyntheticCloses(200);
        for (int i = 0; i < closes.Length; i++)
        {
            stc.UpdateRaw(closes[i]);
            if (stc.IsInitialized && first < 0)
            {
                first = i + 1;
            }
        }

        Assert.Equal(70, first);
    }

    [Theory]
    [InlineData(10, 23, 50, 3)]
    [InlineData(5, 8, 21, 3)]
    [InlineData(14, 12, 26, 5)]
    [InlineData(10, 23, 50, 1)]
    [InlineData(5, 21, 8, 3)]
    public void Values_match_the_from_scratch_reference(int cycle, int fast, int slow, int smoothing)
    {
        decimal[] closes = SyntheticCloses(600);
        decimal?[] want = Reference(closes, cycle, fast, slow, smoothing);
        decimal[] fastEma = Ema(closes, fast);
        decimal[] slowEma = Ema(closes, slow);
        SchaffTrendCycle stc = new(cycle, fast, slow, smoothing);

        for (int i = 0; i < closes.Length; i++)
        {
            stc.UpdateRaw(closes[i]);
            Check.Close(fastEma[i] - slowEma[i], stc.Macd);
            Assert.Equal(want[i].HasValue, stc.IsInitialized);
            if (want[i].HasValue)
            {
                Check.Close(want[i]!.Value, stc.Value);
            }
        }
    }

    [Fact]
    public void Value_stays_within_zero_and_one_hundred()
    {
        SchaffTrendCycle stc = new();
        foreach (decimal close in SyntheticCloses(5000))
        {
            stc.UpdateRaw(close);
            if (stc.IsInitialized)
            {
                Assert.InRange(stc.Value, 0m, 100m);
            }
        }
    }

    [Fact]
    public void Reset_replays_identically()
    {
        decimal[] closes = SyntheticCloses(300);
        SchaffTrendCycle stc = new();
        foreach (decimal close in closes)
        {
            stc.UpdateRaw(close);
        }

        decimal first = stc.Value;
        stc.Reset();
        Assert.False(stc.HasInputs);
        Assert.False(stc.IsInitialized);
        Check.Close(0m, stc.Value);
        Check.Close(0m, stc.Macd);

        foreach (decimal close in closes)
        {
            stc.UpdateRaw(close);
        }

        Check.Close(first, stc.Value);
    }

    [Fact]
    public void A_one_bar_cycle_is_refused()
    {
        // A one-bar window is always flat, so the reading could never leave 50.
        Assert.Equal("cyclePeriod", Assert.Throws<ArgumentOutOfRangeException>(() => new SchaffTrendCycle(1)).ParamName);
    }

    [Theory]
    [InlineData(0, 23, 50, 3)]
    [InlineData(10, 0, 50, 3)]
    [InlineData(10, 23, 0, 3)]
    [InlineData(10, 23, 50, 0)]
    public void Periods_below_one_are_refused(int cycle, int fast, int slow, int smoothing)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new SchaffTrendCycle(cycle, fast, slow, smoothing));
    }

    // Deterministic integer-LCG random walk: no network, no wall clock, same series everywhere.
    private static decimal[] SyntheticCloses(int count)
    {
        long state = 20261220L;
        decimal price = 100m;
        decimal[] closes = new decimal[count];
        for (int i = 0; i < count; i++)
        {
            state = (1103515245L * state + 12345L) % 2147483648L;
            decimal shock = (state % 2001L - 1000L) / 1000m;
            price = Math.Max(1m, price + shock);
            closes[i] = price;
        }

        return closes;
    }

    // The same formula evaluated from lists, independently of the incremental class.
    private static decimal?[] Reference(decimal[] closes, int cycle, int fast, int slow, int smoothing)
    {
        decimal[] fastEma = Ema(closes, fast);
        decimal[] slowEma = Ema(closes, slow);
        List<decimal> macd = [];
        for (int i = Math.Max(fast, slow) - 1; i < closes.Length; i++)
        {
            macd.Add(fastEma[i] - slowEma[i]);
        }

        List<decimal> first = Stochastic(macd, cycle);
        List<decimal> smoothed = Ema([.. first], smoothing).ToList();
        List<decimal> second = Stochastic(smoothed, cycle);
        decimal[] values = Ema([.. second], smoothing);

        decimal?[] result = new decimal?[closes.Length];
        int offset = closes.Length - values.Length;
        for (int i = 0; i < values.Length; i++)
        {
            // The final EMA reports once it has seen `smoothing` values.
            result[offset + i] = i + 1 >= smoothing ? values[i] : null;
        }

        return result;
    }

    private static decimal[] Ema(decimal[] values, int period)
    {
        decimal alpha = 2m / (period + 1);
        decimal[] result = new decimal[values.Length];
        for (int i = 0; i < values.Length; i++)
        {
            result[i] = i == 0 ? values[i] : alpha * values[i] + (1m - alpha) * result[i - 1];
        }

        return result;
    }

    private static List<decimal> Stochastic(List<decimal> values, int cycle)
    {
        List<decimal> result = [];
        decimal previous = 50m;
        for (int i = cycle - 1; i < values.Count; i++)
        {
            decimal highest = decimal.MinValue;
            decimal lowest = decimal.MaxValue;
            for (int j = i - cycle + 1; j <= i; j++)
            {
                highest = Math.Max(highest, values[j]);
                lowest = Math.Min(lowest, values[j]);
            }

            previous = highest == lowest ? previous : (values[i] - lowest) / (highest - lowest) * 100m;
            result.Add(previous);
        }

        return result;
    }
}
