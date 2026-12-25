using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Stochastic RSI: %K = (RSI - LL) / (HH - LL) * 100 over stochPeriod initialised
// RSI values, %D = SMA(dPeriod) of %K. Expected values below were computed
// independently of the implementation (textbook Wilder RSI + stochastic,
// evaluated in Python with Decimal arithmetic; see the PR description).
// A flat RSI window (HH == LL) is reported as the 50 midpoint.
public class StochasticRsiTests
{
    // Table values are quoted to 6 decimal places, hence the wider tolerance.
    private const decimal TableTolerance = 0.000001m;

    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // rsi = 2, stoch = 3, d = 2. RSI by Wilder: gains/losses seed over the
        // first 2 changes, then avg += x - avg/2.
        // close  RSI      window of RSI        %K    %D
        // 12     100      (seed, not admitted)
        // 11     50       [100, 50]
        // 10     25       [100, 50, 25]        0
        // 11     62.5     [50, 25, 62.5]       100   50
        // 12     81.25    [25, 62.5, 81.25]    100   100
        // 12*    45.3125  [81.25, 90.625, 45.3125]  0  50   (*after a 13 close)
        StochasticRsi stochRsi = new(rsiPeriod: 2, stochPeriod: 3, dPeriod: 2);
        foreach (decimal close in new[] { 10m, 11m, 12m, 11m })
        {
            stochRsi.UpdateRaw(close);
        }

        Assert.False(stochRsi.IsInitialized);

        stochRsi.UpdateRaw(10m);
        Check.Close(25m, stochRsi.Rsi);
        Check.Close(0m, stochRsi.ValueK);
        Assert.False(stochRsi.IsInitialized); // %D needs a second %K

        stochRsi.UpdateRaw(11m);
        Check.Close(62.5m, stochRsi.Rsi);
        Check.Close(100m, stochRsi.ValueK);
        Check.Close(50m, stochRsi.ValueD);
        Assert.True(stochRsi.IsInitialized);

        stochRsi.UpdateRaw(12m);
        Check.Close(100m, stochRsi.ValueK);
        Check.Close(100m, stochRsi.ValueD);

        stochRsi.UpdateRaw(13m);
        stochRsi.UpdateRaw(12m);
        Check.Close(45.3125m, stochRsi.Rsi);
        Check.Close(0m, stochRsi.ValueK);
        Check.Close(50m, stochRsi.ValueD);
    }

    [Fact]
    public void Values_match_the_independent_reference_table()
    {
        // rsi = 5, stoch = 5, d = 3; first initialised index is 5 + 5 + 3 - 2 = 11.
        decimal[] closes =
        [
            100m, 102m, 101m, 103m, 105m, 104m, 106m, 108m, 107m, 105m,
            104m, 106m, 109m, 111m, 110m, 108m, 107m, 109m, 112m, 114m,
            113m, 111m, 110m, 112m, 115m, 117m, 116m, 114m, 113m, 115m,
        ];
        (decimal K, decimal D)[] expected =
        [
            (34.521405m, 11.507135m),   // index 11
            (96.898538m, 43.806647m),
            (100m, 77.139981m),
            (69.458479m, 88.785672m),
            (0m, 56.486160m),
            (0m, 23.152826m),
            (38.876672m, 12.958891m),
            (100m, 46.292224m),
            (100m, 79.625557m),
            (70.843875m, 90.281292m),   // index 20
            (0m, 56.947958m),
            (0m, 23.614625m),
            (40.011005m, 13.337002m),
            (100m, 46.670335m),
            (100m, 80.003668m),
            (71.173601m, 90.391200m),
            (0m, 57.057867m),
            (0m, 23.724534m),
            (40.307763m, 13.435921m),   // index 29
        ];

        StochasticRsi stochRsi = new(rsiPeriod: 5, stochPeriod: 5, dPeriod: 3);
        for (int i = 0; i < closes.Length; i++)
        {
            stochRsi.UpdateRaw(closes[i]);
            if (i < 11)
            {
                Assert.False(stochRsi.IsInitialized, $"index {i}");
                continue;
            }

            Assert.True(stochRsi.IsInitialized, $"index {i}");
            Check.Close(expected[i - 11].K, stochRsi.ValueK, TableTolerance, $"%K, index {i}");
            Check.Close(expected[i - 11].D, stochRsi.ValueD, TableTolerance, $"%D, index {i}");
        }
    }

    [Fact]
    public void It_is_initialized_after_rsi_plus_stoch_plus_d_minus_one_prices()
    {
        StochasticRsi stochRsi = new(); // 14 + 14 + 3 - 1 = 30 prices
        for (int i = 1; i <= 29; i++)
        {
            stochRsi.UpdateRaw(100m + (i % 5));
            Assert.False(stochRsi.IsInitialized, $"after {i} prices");
        }

        stochRsi.UpdateRaw(103m);
        Assert.True(stochRsi.IsInitialized);
    }

    [Fact]
    public void A_flat_market_gives_the_midpoint_instead_of_dividing_by_zero()
    {
        // No losses at all pins RSI at 100, so the RSI window is flat.
        StochasticRsi stochRsi = new(rsiPeriod: 5, stochPeriod: 5, dPeriod: 3);
        for (int i = 0; i < 40; i++)
        {
            stochRsi.UpdateRaw(50m);
        }

        Assert.True(stochRsi.IsInitialized);
        Assert.Equal(50m, stochRsi.ValueK);
        Assert.Equal(50m, stochRsi.ValueD);
    }

    [Fact]
    public void A_one_way_rise_pins_percent_K_at_100()
    {
        StochasticRsi stochRsi = new(rsiPeriod: 3, stochPeriod: 3, dPeriod: 1);
        foreach (decimal close in new[] { 10m, 9m, 11m, 10m, 12m, 14m, 16m, 18m, 20m })
        {
            stochRsi.UpdateRaw(close);
        }

        Assert.True(stochRsi.IsInitialized);
        Check.Close(100m, stochRsi.ValueK, TableTolerance);
    }

    [Theory]
    [InlineData(0, 14, 3)]
    [InlineData(14, 0, 3)]
    [InlineData(14, 14, 0)]
    [InlineData(-1, 14, 3)]
    public void A_period_below_one_is_rejected(int rsiPeriod, int stochPeriod, int dPeriod)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new StochasticRsi(rsiPeriod, stochPeriod, dPeriod));
    }

    [Fact]
    public void Reset_forgets_the_rsi_and_its_window()
    {
        StochasticRsi stochRsi = new(rsiPeriod: 2, stochPeriod: 3, dPeriod: 2);
        foreach (decimal close in new[] { 10m, 11m, 12m, 11m, 10m, 11m })
        {
            stochRsi.UpdateRaw(close);
        }

        Assert.True(stochRsi.IsInitialized);

        stochRsi.Reset();

        Assert.False(stochRsi.HasInputs);
        Assert.False(stochRsi.IsInitialized);
        Assert.Equal(0m, stochRsi.ValueK);
        Assert.Equal(0m, stochRsi.ValueD);
        Assert.Equal(0m, stochRsi.Rsi);
    }

    [Fact]
    public void Bars_feed_the_close_like_raw_values()
    {
        StochasticRsi fromBars = new(rsiPeriod: 2, stochPeriod: 3, dPeriod: 2);
        StochasticRsi fromRaw = new(rsiPeriod: 2, stochPeriod: 3, dPeriod: 2);
        foreach (decimal close in new[] { 10m, 11m, 12m, 11m, 10m, 11m, 12m })
        {
            fromBars.Update(Make.Bar(high: close + 1m, low: close - 1m, close: close));
            fromRaw.UpdateRaw(close);
        }

        Assert.Equal(fromRaw.ValueK, fromBars.ValueK);
        Assert.Equal(fromRaw.ValueD, fromBars.ValueD);
    }
}
