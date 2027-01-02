namespace Sireadell.ShuffleTest.Tests;

// The rule on its own. Every expected value here can be worked out with pencil and paper.
public sealed class ShuffleRuleTests
{
    /// <summary>Ten steps of +1 %, each followed by one of -1 %, then 22 of +0.2 %, in log terms.</summary>
    private static double[] Repaired() => [.. Enumerable.Repeat(new[] { 0.01, -0.01 }, 10).SelectMany(x => x), .. Enumerable.Repeat(0.002, 22)];

    private static double[] Bunched() => [.. Enumerable.Repeat(-0.01, 10), .. Enumerable.Repeat(0.01, 10), .. Enumerable.Repeat(0.002, 22)];

    [Fact]
    public void The_worst_fall_is_measured_from_the_running_high()
    {
        // Levels 3, 1, 2, -2, 3. The high stays 3 until the end, so the worst fall is from 3 to -2.
        Assert.Equal(5d, ShuffleRule.MaxDrop([3d, -2d, 1d, -4d, 5d]));
    }

    [Fact]
    public void The_start_of_the_window_counts_as_a_high()
    {
        // Levels -2, 1, 0: two below the start, then one below the new high.
        Assert.Equal(2d, ShuffleRule.MaxDrop([-2d, 3d, -1d]));
        Assert.Equal(0d, ShuffleRule.MaxDrop([]));
    }

    [Fact]
    public void Returns_are_logs_of_neighbouring_closes()
    {
        double[] returns = ShuffleRule.LogReturns([100m, 200m, 100m]);

        Assert.Equal(2, returns.Length);
        Assert.Equal(Math.Log(2d), returns[0], 12);
        Assert.Equal(-Math.Log(2d), returns[1], 12);
        Assert.Empty(ShuffleRule.LogReturns([100m]));
    }

    [Fact]
    public void An_even_rise_ties_with_every_shuffle_and_never_passes()
    {
        ShuffleReading reading = ShuffleRule.Read(Enumerable.Repeat(0.01, 42).ToArray(), 999, 0.95m, 7);

        Assert.Equal(0d, reading.Actual);
        Assert.Equal(0d, reading.Room);
        Assert.Equal(1m, reading.PassShare);
        Assert.False(reading.Passes(0.05m));
    }

    [Fact]
    public void Two_rises_and_two_falls_give_the_shares_of_the_six_possible_orders()
    {
        // +3 and -2, twice each. Six orders are equally likely. Where the two falls touch (++--, +--+, --++) the worst
        // fall is 4. Where they do not (+-+-, -++-, -+-+) it is 2. So 2 has a true share of one half, and 4 is the
        // largest possible, which is also where 95 % of the orders end.
        ShuffleReading apart = ShuffleRule.Read([0.03, -0.02, 0.03, -0.02], 9_999, 0.95m, 7);
        ShuffleReading together = ShuffleRule.Read([0.03, 0.03, -0.02, -0.02], 9_999, 0.95m, 7);

        Assert.Equal(0.02, apart.Actual, 12);
        Assert.InRange(apart.PassShare, 0.48m, 0.52m);   // four standard errors of 0.005 either side
        Assert.Equal(0.04, apart.Room, 12);
        Assert.Equal(1m, together.PassShare);
        Assert.Equal(0.04, together.Room, 12);
    }

    [Fact]
    public void Falls_that_are_repaired_at_once_score_lower_than_the_same_falls_in_a_row()
    {
        ShuffleReading repaired = ShuffleRule.Read(Repaired(), 999, 0.95m, 7);
        ShuffleReading bunched = ShuffleRule.Read(Bunched(), 999, 0.95m, 7);

        Assert.Equal(0.01, repaired.Actual, 12);
        Assert.Equal(0.10, bunched.Actual, 12);
        Assert.True(repaired.Passes(0.05m), $"p {repaired.PassShare}");
        Assert.Equal(1m, bunched.PassShare);             // no order can fall further than all ten falls in a row
    }

    [Fact]
    public void One_large_fall_can_never_pass_because_no_order_avoids_it()
    {
        double[] returns = [.. Enumerable.Repeat(0.002, 20), -0.03, .. Enumerable.Repeat(0.002, 21)];

        Assert.Equal(1m, ShuffleRule.Read(returns, 999, 0.95m, 7).PassShare);
    }

    [Fact]
    public void Fifty_of_a_thousand_passes_at_five_percent_and_fifty_one_does_not()
    {
        Assert.True(new ShuffleReading(0d, 1d, 49, 999).Passes(0.05m));
        Assert.False(new ShuffleReading(0d, 1d, 50, 999).Passes(0.05m));
        Assert.Equal(0.05m, new ShuffleReading(0d, 1d, 49, 999).PassShare);
    }

    [Fact]
    public void The_same_seed_gives_the_same_reading_and_the_input_is_left_alone()
    {
        double[] returns = Repaired();
        ulong seed = ShuffleRule.SeedFor(20260101L, 1_735_704_000_000_000_000L);

        Assert.Equal(ShuffleRule.Read(returns, 999, 0.95m, seed), ShuffleRule.Read(returns, 999, 0.95m, seed));
        Assert.Equal(Repaired(), returns);
        Assert.NotEqual(seed, ShuffleRule.SeedFor(20260101L, 1_735_718_400_000_000_000L));
    }

    [Fact]
    public void The_placebo_keeps_the_stop_distance_and_ignores_the_real_order()
    {
        // The two falls touch, so the real order can never pass. The placebo judges a random order, and in half of
        // the six possible orders the falls do not touch.
        double[] returns = [0.03, 0.03, -0.02, -0.02];
        int apart = 0;
        for (ulong seed = 0; seed < 2_000; seed++)
        {
            ShuffleReading gate = ShuffleRule.Read(returns, 19, 0.95m, seed);
            ShuffleReading placebo = ShuffleRule.Read(returns, 19, 0.95m, seed, placebo: true);
            Assert.Equal(gate.Room, placebo.Room);
            Assert.Equal(0.04, gate.Actual, 12);
            apart += placebo.Actual < 0.03 ? 1 : 0;
        }

        Assert.InRange(apart, 900, 1_100);               // 1,000 expected, standard error 22
    }

    [Fact]
    public void The_generator_gives_the_published_first_values_for_seed_zero()
    {
        SplitMix64 random = new(0);

        Assert.Equal(0xE220A8397B1DCDAFUL, random.Next());
        Assert.Equal(0x6E789E6AA1B965F4UL, random.Next());
        Assert.Equal(0x06C45D188009454FUL, random.Next());
    }

    [Fact]
    public void A_shuffle_keeps_every_value_and_reaches_every_order_about_equally()
    {
        SplitMix64 random = new(11);
        Dictionary<string, int> seen = new(StringComparer.Ordinal);
        for (int i = 0; i < 6_000; i++)
        {
            double[] values = [1d, 2d, 3d];
            random.Shuffle(values);
            string order = string.Join(' ', values);
            seen[order] = seen.GetValueOrDefault(order) + 1;
        }

        Assert.Equal(6, seen.Count);
        Assert.All(seen.Values, n => Assert.InRange(n, 850, 1_150));   // 1,000 expected, standard error 29
    }

    [Fact]
    public void The_size_risks_one_percent_of_equity_and_stops_at_half_of_it()
    {
        // A fall to 80 % of 50,000 costs 10,000 per coin. One percent of 100,000 is 1,000, so 0.1 coin.
        Assert.Equal(0.1m, ShuffleRule.Size(100_000m, 50_000m, -Math.Log(0.8), 0.01m, 0.50m), 10);

        // A fall to 99 % costs 500 per coin, which would allow 2 coins. Half of equity buys 1.
        Assert.Equal(1m, ShuffleRule.Size(100_000m, 50_000m, -Math.Log(0.99), 0.01m, 0.50m), 10);
        Assert.Equal(0m, ShuffleRule.Size(100_000m, 50_000m, 0d, 0.01m, 0.50m));
        Assert.Equal(0m, ShuffleRule.Size(0m, 50_000m, 0.2, 0.01m, 0.50m));
    }

    [Fact]
    public void The_stop_follows_the_highest_close_and_never_moves_down()
    {
        StopTrail trail = new(-Math.Log(0.8), 50_000m);
        List<decimal> levels = [trail.Level];
        foreach (decimal close in new[] { 49_000m, 60_000m, 45_000m, 55_000m, 60_000m, 61_000m })
        {
            trail.OnClose(close);
            levels.Add(trail.Level);
        }

        Assert.Equal(new[] { 40_000m, 40_000m, 48_000m, 48_000m, 48_000m, 48_000m, 48_800m }, levels.Select(l => Math.Round(l, 6)));
        Assert.Equal(6, trail.BarsHeld);
        Assert.Throws<ArgumentOutOfRangeException>(() => new StopTrail(0d, 50_000m));
    }
}
