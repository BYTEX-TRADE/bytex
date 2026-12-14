using Bytex.Core.Model;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

public class KaufmanAdaptiveMovingAverageTests
{
    [Fact]
    public void A_one_way_path_uses_the_squared_fast_constant()
    {
        KaufmanAdaptiveMovingAverage kama = new(2, 2, 3);
        kama.UpdateRaw(10m);
        kama.UpdateRaw(10m);
        kama.UpdateRaw(14m);

        // Net change 4 over a path of 0 + 4, so the gain is (2/3)^2.
        Check.Close(10m + 16m / 9m, kama.Value);
    }

    [Fact]
    public void A_round_trip_uses_the_squared_slow_constant()
    {
        KaufmanAdaptiveMovingAverage kama = new(2, 2, 3);
        kama.UpdateRaw(10m);
        kama.UpdateRaw(12m);
        kama.UpdateRaw(10m);

        // Net change 0 over a path of 4. Seed 11 plus (1/2)^2 times -1.
        Assert.Equal(10.75m, kama.Value);
    }

    [Fact]
    public void The_first_full_window_seeds_the_average()
    {
        KaufmanAdaptiveMovingAverage kama = new(3);
        kama.UpdateRaw(7m);
        kama.UpdateRaw(9m);
        Assert.True(kama.HasInputs);
        Assert.False(kama.IsInitialized);
        Assert.Equal(8m, kama.Value);

        kama.UpdateRaw(14m);
        Assert.True(kama.IsInitialized);
        Assert.Equal(3, kama.Count);
        Assert.Equal(10m, kama.Value);
    }

    [Fact]
    public void A_flat_path_keeps_converging_after_the_last_move_rolls_out()
    {
        KaufmanAdaptiveMovingAverage kama = new(2, 3, 7);
        kama.UpdateRaw(2m);
        kama.UpdateRaw(6m);
        kama.UpdateRaw(6m);
        Assert.Equal(4.5m, kama.Value); // 4 + (6 - 4)/4

        kama.UpdateRaw(6m);
        Assert.Equal(4.59375m, kama.Value); // 4.5 + (6 - 4.5)/16
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(10)]
    public void Rolling_updates_match_paths_recomputed_from_scratch(int period)
    {
        decimal[] prices = Series.Closes;
        KaufmanAdaptiveMovingAverage kama = new(period, 3, 7);
        decimal expected = prices.Take(period).Average();
        for (int i = 0; i < prices.Length; i++)
        {
            kama.UpdateRaw(prices[i]);
            if (i < period)
            {
                continue;
            }

            decimal distance = 0m;
            for (int j = i - period; j < i; j++)
            {
                distance += Math.Abs(prices[j + 1] - prices[j]);
            }

            decimal ratio = distance == 0m ? 0m : Math.Abs(prices[i] - prices[i - period]) / distance;
            decimal weight = (1m + ratio) * (1m + ratio) / 16m;
            expected = weight * prices[i] + (1m - weight) * expected;
            Check.Close(expected, kama.Value);
        }
    }

    [Fact]
    public void Reset_discards_the_seed_and_path()
    {
        KaufmanAdaptiveMovingAverage kama = new(2, 2, 3);
        kama.UpdateRaw(300m);
        kama.UpdateRaw(80m);
        kama.UpdateRaw(90m);
        kama.Reset();

        Assert.False(kama.HasInputs);
        Assert.False(kama.IsInitialized);
        Assert.Equal(0, kama.Count);
        Assert.Equal(0m, kama.Value);
        kama.UpdateRaw(10m);
        kama.UpdateRaw(12m);
        kama.UpdateRaw(10m);
        Assert.Equal(10.75m, kama.Value);
    }

    [Theory]
    [InlineData(0, 2, 3)]
    [InlineData(2, 0, 3)]
    [InlineData(2, 2, -1)]
    public void Periods_must_be_positive(int period, int fast, int slow)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new KaufmanAdaptiveMovingAverage(period, fast, slow));
    }

    [Fact]
    public void Factory_selects_the_quote_side()
    {
        BuiltinIndicatorFactory factory = new();
        KaufmanAdaptiveMovingAverage kama = Assert.IsType<KaufmanAdaptiveMovingAverage>(
            factory.Create("kama", new Dictionary<string, string> { ["period"] = "1", ["priceType"] = "ask" }));

        kama.Update(Make.Quote(bid: 10m, ask: 12m));
        Assert.Equal(PriceType.Ask, kama.PriceType);
        Assert.Equal(12m, kama.Value);
        Assert.True(kama.IsInitialized);
    }
}
