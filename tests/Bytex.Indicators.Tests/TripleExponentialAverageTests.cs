using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// TRIX = 100 * (EMA3_t / EMA3_{t-1} - 1), where each stage uses the Engine EMA seed.
// Stage 1 initializes at bar N, stage 2 at bar 2N - 1, stage 3 at bar 3N - 2,
// so the first valid TRIX comparison occurs at bar 3N - 1.
public class TripleExponentialAverageTests
{
    [Fact]
    public void Specification_example_period_three_produces_twelve_point_five_on_eighth_close()
    {
        TripleExponentialAverage trix = new(3);
        decimal[] closes = [8m, 8m, 8m, 8m, 8m, 8m, 8m, 16m];

        for (int i = 0; i < 7; i++)
        {
            trix.UpdateRaw(closes[i]);
            Assert.True(trix.HasInputs);
            Assert.False(trix.IsInitialized, $"bar #{i + 1}");
            Assert.Equal(0m, trix.Value);
        }

        trix.UpdateRaw(closes[7]);

        Assert.True(trix.IsInitialized);
        Check.Close(12.5m, trix.Value);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(5)]
    public void Values_match_independent_triple_ema_reference_on_long_series(int period)
    {
        decimal[] closes = Series.Closes;
        decimal?[] want = ComputeReferenceTrix(closes, period);
        TripleExponentialAverage trix = new(period);

        for (int i = 0; i < closes.Length; i++)
        {
            trix.UpdateRaw(closes[i]);
            Assert.Equal(want[i].HasValue, trix.IsInitialized);
            if (want[i] is { } expected)
            {
                Check.Close(expected, trix.Value, because: $"index {i}");
            }
            else
            {
                Assert.Equal(0m, trix.Value);
            }
        }
    }

    [Fact]
    public void Zero_previous_third_ema_reports_zero_without_overflow()
    {
        TripleExponentialAverage trix = new(2);

        for (int i = 0; i < 4; i++)
        {
            trix.UpdateRaw(0m);
            Assert.False(trix.IsInitialized);
        }

        trix.UpdateRaw(0m);
        Assert.True(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);

        trix.UpdateRaw(10m);
        Assert.True(trix.IsInitialized);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    public void Non_positive_period_is_rejected(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new TripleExponentialAverage(period));
    }

    [Fact]
    public void Reset_restores_initial_state_and_replays_identically()
    {
        TripleExponentialAverage trix = new(3);
        decimal[] series = [10m, 11m, 12m, 11.5m, 13m, 14m, 15m, 16m, 15.5m, 17m];
        List<(bool Init, decimal Value)> first = [];

        foreach (decimal close in series)
        {
            trix.UpdateRaw(close);
            first.Add((trix.IsInitialized, trix.Value));
        }

        trix.Reset();
        Assert.False(trix.HasInputs);
        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);

        for (int i = 0; i < series.Length; i++)
        {
            trix.UpdateRaw(series[i]);
            Assert.Equal(first[i].Init, trix.IsInitialized);
            Assert.Equal(first[i].Value, trix.Value);
        }
    }

    private static decimal?[] ComputeReferenceTrix(decimal[] closes, int period)
    {
        decimal alpha = 2m / (period + 1);
        decimal?[] result = new decimal?[closes.Length];

        decimal ema1 = 0m, ema2 = 0m, ema3 = 0m;
        int c1 = 0, c2 = 0, c3 = 0;
        decimal prevEma3 = 0m;
        bool hasPrev = false;

        for (int i = 0; i < closes.Length; i++)
        {
            decimal x = closes[i];
            ema1 = c1 == 0 ? x : alpha * x + (1m - alpha) * ema1;
            c1++;
            if (c1 < period) continue;

            ema2 = c2 == 0 ? ema1 : alpha * ema1 + (1m - alpha) * ema2;
            c2++;
            if (c2 < period) continue;

            ema3 = c3 == 0 ? ema2 : alpha * ema2 + (1m - alpha) * ema3;
            c3++;
            if (c3 < period) continue;

            if (hasPrev)
            {
                result[i] = prevEma3 == 0m ? 0m : (ema3 - prevEma3) / prevEma3 * 100m;
            }
            prevEma3 = ema3;
            hasPrev = true;
        }

        return result;
    }
}
