using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Laguerre RSI (Ehlers): four-stage Laguerre filter with gamma, RSI ratio over
// successive stage differences. First input seeds all stages; initialized on
// the fourth input.
public class LaguerreRsiTests
{
    // Independent reference: the textbook recurrence, written out plainly.
    private static decimal[] Reference(decimal[] prices, decimal gamma)
    {
        decimal[] l = [prices[0], prices[0], prices[0], prices[0]];
        decimal[] output = new decimal[prices.Length];
        for (int i = 1; i < prices.Length; i++)
        {
            decimal l0 = (1m - gamma) * prices[i] + gamma * l[0];
            decimal l1 = -gamma * l0 + l[0] + gamma * l[1];
            decimal l2 = -gamma * l1 + l[1] + gamma * l[2];
            decimal l3 = -gamma * l2 + l[2] + gamma * l[3];
            l = [l0, l1, l2, l3];
            decimal cu = Math.Max(l0 - l1, 0m) + Math.Max(l1 - l2, 0m) + Math.Max(l2 - l3, 0m);
            decimal cd = Math.Max(l1 - l0, 0m) + Math.Max(l2 - l1, 0m) + Math.Max(l3 - l2, 0m);
            output[i] = cu + cd == 0m ? 0m : cu / (cu + cd) * 100m;
        }
        return output;
    }

    [Theory]
    [InlineData("0.5")]
    [InlineData("0.2")]
    [InlineData("0.8")]
    public void Values_match_the_reference_recurrence(string gammaText)
    {
        decimal gamma = decimal.Parse(gammaText, System.Globalization.CultureInfo.InvariantCulture);
        decimal[] closes = Series.Closes;
        decimal[] want = Reference(closes, gamma);
        LaguerreRsi lrsi = new(gamma);
        for (int i = 0; i < closes.Length; i++)
        {
            lrsi.UpdateRaw(closes[i]);
            Assert.Equal(i >= 3, lrsi.IsInitialized);
            if (lrsi.IsInitialized)
            {
                Check.Close(want[i], lrsi.Value, because: $"index {i}");
                Assert.InRange(lrsi.Value, 0m, 100m);
            }
        }
    }

    [Fact]
    public void A_rising_series_reads_high_and_a_falling_series_reads_low()
    {
        LaguerreRsi up = new();
        LaguerreRsi down = new();
        for (int i = 0; i < 30; i++)
        {
            up.UpdateRaw(100m + i);
            down.UpdateRaw(130m - i);
        }
        Assert.True(up.Value > 90m, $"rising series read {up.Value}");
        Assert.True(down.Value < 10m, $"falling series read {down.Value}");
    }

    [Fact]
    public void A_constant_series_gives_zero()
    {
        LaguerreRsi lrsi = new();
        for (int i = 0; i < 12; i++)
        {
            lrsi.UpdateRaw(19.99m);
        }
        Assert.True(lrsi.IsInitialized);
        Assert.Equal(0m, lrsi.Value);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("1")]
    [InlineData("-0.5")]
    [InlineData("1.5")]
    public void Gamma_outside_the_open_unit_interval_is_refused(string gammaText)
    {
        decimal gamma = decimal.Parse(gammaText, System.Globalization.CultureInfo.InvariantCulture);
        Assert.Throws<ArgumentOutOfRangeException>(() => new LaguerreRsi(gamma));
    }

    [Fact]
    public void Reset_returns_to_the_uninitialized_state()
    {
        LaguerreRsi lrsi = new();
        foreach (decimal v in new[] { 10m, 11m, 12m, 13m, 12m })
        {
            lrsi.UpdateRaw(v);
        }
        Assert.True(lrsi.IsInitialized);
        lrsi.Reset();
        Assert.False(lrsi.HasInputs);
        Assert.False(lrsi.IsInitialized);
        Assert.Equal(0m, lrsi.Value);
    }
}
