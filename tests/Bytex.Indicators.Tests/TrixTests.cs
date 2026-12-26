using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// TRIX (Hutson, 1983): the one-bar percentage rate of change of a triple-smoothed EMA,
// TRIX = 100 * (EMA3(t) - EMA3(t-1)) / EMA3(t-1) where EMA3 = EMA(EMA(EMA(close)), period)
// and every EMA follows the engine convention (alpha = 2 / (period + 1), seeded with its
// first observation). The expected values below were computed independently of this code
// with a decimal-precision Python implementation of that formula; the naive reference in
// Support/Reference.cs recomputes the whole series from scratch for the long-series test.
public class TrixTests
{
    [Fact]
    public void Values_match_an_independently_computed_table()
    {
        // Period 3 on a rising series. The first defined value is input 3 * 3 - 1 = 8;
        // before that the indicator reports zero and IsInitialized stays false.
        decimal[] inputs = [100m, 102m, 101m, 103m, 105m, 104m, 106m, 108m, 107m, 109m, 111m, 110m, 112m, 114m, 113m];
        decimal[] want =
        [
            0m, 0m, 0m, 0m, 0m, 0m, 0m,
            0.9804663840096910963052695336m,
            0.8472352389878163074039362699m,
            0.8707854726590089587747667373m,
            1.025418966104974157230908136m,
            0.8679573932551480110164699874m,
            0.8733723156345850012318527744m,
            1.013081268331813384660543552m,
            0.8535225342482086341587581860m,
        ];
        Trix trix = new(3);

        for (int i = 0; i < inputs.Length; i++)
        {
            trix.UpdateRaw(inputs[i]);
            Check.Close(want[i], trix.Value, because: $"index {i}");
            Assert.Equal(i >= 7, trix.IsInitialized);
        }
    }

    [Theory]
    [InlineData(2)]
    [InlineData(7)]
    [InlineData(15)]
    public void Values_match_the_naive_reference_on_a_long_series(int period)
    {
        decimal[] closes = Series.Closes;
        decimal?[] want = Reference.Trix(closes, period);
        Trix trix = new(period);

        for (int i = 0; i < closes.Length; i++)
        {
            trix.UpdateRaw(closes[i]);
            if (want[i] is decimal expected)
            {
                Assert.True(trix.IsInitialized, $"index {i}");
                Check.Close(expected, trix.Value, because: $"index {i}");
            }
            else
            {
                Assert.False(trix.IsInitialized, $"index {i}");
                Assert.Equal(0m, trix.Value);
            }
        }
    }

    [Fact]
    public void It_becomes_initialized_on_exactly_the_3N_minus_1th_input()
    {
        Trix trix = new(4);

        for (int i = 1; i <= 10; i++)
        {
            trix.UpdateRaw(100m + i);
            Assert.True(trix.HasInputs);
            Assert.False(trix.IsInitialized, $"after {i} inputs");
        }

        trix.UpdateRaw(111m);
        Assert.True(trix.IsInitialized);
        Assert.Equal(11, trix.Count);
        Assert.Equal(4, trix.Period);
    }

    [Fact]
    public void Period_one_is_the_plain_one_bar_percentage_change()
    {
        // With period 1 every EMA stage passes its input through, so TRIX is ROC(1).
        Trix trix = new(1);

        trix.UpdateRaw(100m);
        Assert.False(trix.IsInitialized);
        trix.UpdateRaw(110m);
        Assert.True(trix.IsInitialized);
        Check.Close(10m, trix.Value);
        trix.UpdateRaw(99m);
        Check.Close(-10m, trix.Value);
    }

    [Fact]
    public void A_constant_series_reads_zero_once_initialized()
    {
        Trix trix = new(3);

        for (int i = 0; i < 20; i++)
        {
            trix.UpdateRaw(50m);
        }

        Assert.True(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);
    }

    [Fact]
    public void A_falling_series_reads_negative_and_a_rising_one_positive()
    {
        Trix falling = new(3);
        Trix rising = new(3);
        for (int i = 0; i < 30; i++)
        {
            falling.UpdateRaw(200m - i);
            rising.UpdateRaw(100m + i);
        }

        Assert.True(falling.Value < 0m, $"falling {falling.Value}");
        Assert.True(rising.Value > 0m, $"rising {rising.Value}");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void A_period_below_one_is_rejected(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new Trix(period));
    }

    [Fact]
    public void Reset_clears_all_three_smoothing_stages()
    {
        Trix trix = new(3);
        for (int i = 0; i < 15; i++)
        {
            trix.UpdateRaw(100m + i);
        }

        trix.Reset();

        Assert.False(trix.HasInputs);
        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);
        Assert.Equal(0, trix.Count);

        // If any stage had kept its state, the replayed table would not reproduce.
        decimal[] inputs = [100m, 102m, 101m, 103m, 105m, 104m, 106m, 108m];
        foreach (decimal input in inputs)
        {
            trix.UpdateRaw(input);
        }

        Check.Close(0.9804663840096910963052695336m, trix.Value);
    }
}
