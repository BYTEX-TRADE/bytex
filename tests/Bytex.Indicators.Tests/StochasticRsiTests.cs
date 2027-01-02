using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Stochastic RSI: raw %K = (RSI - lowest RSI) / (highest RSI - lowest RSI) * 100 over the
// stochastic window, %K = SMA(raw %K, k), %D = SMA(%K, d). Expected values below come from a
// plain reference implementation written from that definition, not from the indicator itself.
public class StochasticRsiTests
{
    private static readonly decimal[] Closes =
        [44.34m, 44.09m, 44.15m, 43.61m, 44.33m, 44.83m, 45.10m, 45.42m, 45.84m, 46.08m,
         45.89m, 46.03m, 45.61m, 46.28m, 46.28m, 46.00m, 46.03m, 46.41m, 46.22m, 45.64m,
         46.21m, 46.25m, 45.71m, 46.45m, 45.78m, 45.35m, 44.03m, 44.18m, 44.22m, 44.57m,
         43.42m, 42.66m, 43.13m, 43.31m, 43.66m, 43.90m, 44.10m, 43.80m, 44.40m, 44.90m];

    [Theory]
    [InlineData(14, 14, 3, 3)]
    [InlineData(5, 5, 2, 2)]
    [InlineData(2, 3, 1, 1)]
    public void Values_match_the_naive_reference(int rsiPeriod, int stochasticPeriod, int kPeriod, int dPeriod)
    {
        (decimal?[] wantK, decimal?[] wantD) = Reference(Closes, rsiPeriod, stochasticPeriod, kPeriod, dPeriod);
        StochasticRsi indicator = new(rsiPeriod, stochasticPeriod, kPeriod, dPeriod);

        for (int i = 0; i < Closes.Length; i++)
        {
            indicator.UpdateRaw(Closes[i]);
            Assert.Equal(wantD[i].HasValue, indicator.IsInitialized);
            if (wantK[i] is { } expectedK)
            {
                Check.Close(expectedK, indicator.ValueK, 0.000000001m);
            }

            if (wantD[i] is { } expectedD)
            {
                Check.Close(expectedD, indicator.ValueD, 0.000000001m);
                Assert.InRange(indicator.ValueK, 0m, 100m);
                Assert.InRange(indicator.ValueD, 0m, 100m);
            }
        }
    }

    [Fact]
    public void A_flat_series_reads_as_the_neutral_midpoint()
    {
        StochasticRsi indicator = new(2, 3, 2, 2);
        for (int i = 0; i < 30; i++)
        {
            indicator.UpdateRaw(100m);
        }

        Assert.True(indicator.IsInitialized);
        Check.Close(50m, indicator.ValueK);
        Check.Close(50m, indicator.ValueD);
    }

    [Fact]
    public void A_relentless_rise_pins_the_top_of_the_range()
    {
        StochasticRsi indicator = new(3, 4, 2, 2);
        for (int i = 1; i <= 40; i++)
        {
            indicator.UpdateRaw(100m + i);
        }

        Assert.True(indicator.IsInitialized);
        Check.Close(100m, indicator.RsiValue);
        Check.Close(50m, indicator.ValueK); // RSI flat at 100: neutral, not pinned
    }

    [Fact]
    public void Reset_returns_to_a_fresh_state()
    {
        StochasticRsi indicator = new(3, 4, 2, 2);
        foreach (decimal close in Closes)
        {
            indicator.UpdateRaw(close);
        }

        indicator.Reset();
        Assert.False(indicator.HasInputs);
        Assert.False(indicator.IsInitialized);
        Check.Close(0m, indicator.ValueK);
        Check.Close(0m, indicator.ValueD);

        StochasticRsi fresh = new(3, 4, 2, 2);
        foreach (decimal close in Closes)
        {
            indicator.UpdateRaw(close);
            fresh.UpdateRaw(close);
            Check.Close(fresh.ValueK, indicator.ValueK);
            Check.Close(fresh.ValueD, indicator.ValueD);
        }
    }

    [Theory]
    [InlineData(0, 14, 3, 3)]
    [InlineData(14, 0, 3, 3)]
    [InlineData(14, 14, 0, 3)]
    [InlineData(14, 14, 3, 0)]
    public void Periods_below_one_are_refused(int rsi, int stochastic, int k, int d) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new StochasticRsi(rsi, stochastic, k, d));

    // Plain reference: Wilder RSI by the textbook recurrence, then windowed min/max and
    // simple averages by direct summation. Shares no code with the indicator under test.
    private static (decimal?[] K, decimal?[] D) Reference(
        decimal[] closes, int rsiPeriod, int stochasticPeriod, int kPeriod, int dPeriod)
    {
        decimal?[] rsi = new decimal?[closes.Length];
        decimal avgGain = 0m, avgLoss = 0m;
        for (int i = 1; i < closes.Length; i++)
        {
            decimal change = closes[i] - closes[i - 1];
            decimal gain = Math.Max(change, 0m), loss = Math.Max(-change, 0m);
            if (i <= rsiPeriod)
            {
                avgGain += gain / rsiPeriod;
                avgLoss += loss / rsiPeriod;
            }
            else
            {
                avgGain = (avgGain * (rsiPeriod - 1) + gain) / rsiPeriod;
                avgLoss = (avgLoss * (rsiPeriod - 1) + loss) / rsiPeriod;
            }

            if (i >= rsiPeriod)
            {
                rsi[i] = avgGain + avgLoss == 0m ? 50m : avgGain / (avgGain + avgLoss) * 100m;
            }
        }

        decimal?[] rawK = new decimal?[closes.Length];
        for (int i = 0; i < closes.Length; i++)
        {
            if (rsi[i] is not { } current || i - stochasticPeriod + 1 < 0)
            {
                continue;
            }

            decimal hi = decimal.MinValue, lo = decimal.MaxValue;
            bool full = true;
            for (int j = i - stochasticPeriod + 1; j <= i; j++)
            {
                if (rsi[j] is not { } v) { full = false; break; }
                hi = Math.Max(hi, v);
                lo = Math.Min(lo, v);
            }

            if (full)
            {
                rawK[i] = hi == lo ? 50m : (current - lo) / (hi - lo) * 100m;
            }
        }

        return (Smooth(rawK, kPeriod), Smooth(Smooth(rawK, kPeriod), dPeriod));
    }

    private static decimal?[] Smooth(decimal?[] values, int period)
    {
        decimal?[] result = new decimal?[values.Length];
        for (int i = 0; i < values.Length; i++)
        {
            if (i - period + 1 < 0)
            {
                continue;
            }

            decimal sum = 0m;
            bool full = true;
            for (int j = i - period + 1; j <= i; j++)
            {
                if (values[j] is not { } v) { full = false; break; }
                sum += v;
            }

            if (full)
            {
                result[i] = sum / period;
            }
        }

        return result;
    }
}
