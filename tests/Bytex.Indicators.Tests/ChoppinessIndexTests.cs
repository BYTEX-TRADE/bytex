using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// E.W. Dreiss Choppiness Index:
//   CHOP(N) = 100 * log10(sum(TR, N) / (max(High, N) - min(Low, N))) / log10(N)
// Reference values below are computed independently from the textbook formula.
public class ChoppinessIndexTests
{
    [Fact]
    public void Values_match_an_independently_computed_table_including_gaps()
    {
        // N = 3, log10(3) = 0.47712125471966244
        // Bar 0: H=10, L=8,  C=9   -> TR=2  (warming up)
        // Bar 1: H=12, L=9,  C=11  -> TR=3  (warming up)
        // Bar 2: H=14, L=11, C=13  -> TR=3  sumTR=8,  maxH=14, minL=8,  range=6 -> 100*log10(8/6)/log10(3)  = 26.185950714291486
        // Bar 3: H=13, L=10, C=11  -> TR=3  sumTR=9,  maxH=14, minL=9,  range=5 -> 100*log10(9/5)/log10(3)  = 53.50264792820728
        // Bar 4: H=16, L=14, C=15  -> TR=5  sumTR=11, maxH=16, minL=10, range=6 -> 100*log10(11/6)/log10(3) = 55.17285850726806
        ChoppinessIndex chop = new(3);

        chop.Update(Make.Bar(10m, 8m, 9m));
        Assert.False(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

        chop.Update(Make.Bar(12m, 9m, 11m));
        Assert.False(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

        chop.Update(Make.Bar(14m, 11m, 13m));
        Assert.True(chop.IsInitialized);
        Check.Close(26.185950714291486m, chop.Value, 1e-10m);

        chop.Update(Make.Bar(13m, 10m, 11m));
        Check.Close(53.50264792820728m, chop.Value, 1e-10m);

        chop.Update(Make.Bar(16m, 14m, 15m));
        Check.Close(55.17285850726806m, chop.Value, 1e-10m);
    }

    [Fact]
    public void Pure_linear_trend_reads_zero_and_pure_range_oscillation_reads_one_hundred()
    {
        ChoppinessIndex trend = new(4);
        for (int i = 0; i < 4; i++)
        {
            decimal low = 100m + i;
            trend.Update(Make.Bar(low + 1m, low, low + 1m));
        }

        Assert.True(trend.IsInitialized);
        Check.Close(0m, trend.Value, 1e-12m);

        ChoppinessIndex range = new(4);
        for (int i = 0; i < 4; i++)
        {
            range.Update(Make.Bar(105m, 100m, 102.5m));
        }

        Assert.True(range.IsInitialized);
        Check.Close(100m, range.Value, 1e-12m);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(5)]
    [InlineData(14)]
    public void Values_match_the_naive_reference_on_the_shared_bar_series(int period)
    {
        ChoppinessIndex chop = new(period);
        decimal[] trs = new decimal[Series.Bars.Length];
        for (int i = 0; i < Series.Bars.Length; i++)
        {
            var b = Series.Bars[i];
            decimal tr = b.High - b.Low;
            if (i > 0)
            {
                decimal prevClose = Series.Bars[i - 1].Close;
                tr = Math.Max(tr, Math.Max(Math.Abs(b.High - prevClose), Math.Abs(b.Low - prevClose)));
            }

            trs[i] = tr;
            chop.Update(Make.Bar(b.High, b.Low, b.Close));

            if (i + 1 < period)
            {
                Assert.False(chop.IsInitialized);
                continue;
            }

            Assert.True(chop.IsInitialized);
            decimal sumTr = 0m;
            decimal maxH = decimal.MinValue;
            decimal minL = decimal.MaxValue;
            for (int j = i - period + 1; j <= i; j++)
            {
                sumTr += trs[j];
                maxH = Math.Max(maxH, Series.Bars[j].High);
                minL = Math.Min(minL, Series.Bars[j].Low);
            }

            decimal span = maxH - minL;
            decimal expected = span <= 0m || sumTr <= 0m
                ? 0m
                : Math.Clamp((decimal)(100.0 * Math.Log10((double)(sumTr / span)) / Math.Log10(period)), 0m, 100m);

            Check.Close(expected, chop.Value, 1e-10m);
        }
    }

    [Fact]
    public void Flat_market_and_period_below_two_are_handled_safely()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChoppinessIndex(1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChoppinessIndex(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChoppinessIndex(-5));

        ChoppinessIndex flat = new(3);
        for (int i = 0; i < 4; i++)
        {
            flat.Update(Make.Bar(50m, 50m, 50m));
        }

        Assert.True(flat.IsInitialized);
        Assert.Equal(0m, flat.Value);
    }

    [Fact]
    public void Reset_restores_initial_state_and_replays_identically()
    {
        ChoppinessIndex chop = new(5);
        decimal[] firstRun = new decimal[12];
        for (int i = 0; i < firstRun.Length; i++)
        {
            var b = Series.Bars[i];
            chop.Update(Make.Bar(b.High, b.Low, b.Close));
            firstRun[i] = chop.Value;
        }

        chop.Reset();
        Assert.False(chop.HasInputs);
        Assert.False(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

        for (int i = 0; i < firstRun.Length; i++)
        {
            var b = Series.Bars[i];
            chop.Update(Make.Bar(b.High, b.Low, b.Close));
            Assert.Equal(firstRun[i], chop.Value);
        }
    }
}
