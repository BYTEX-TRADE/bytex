namespace Sireadell.BaselTrafficLight.Tests;

// The rule on its own. The expected values are worked out by hand in the comments.
public sealed class TrafficLightTests
{
    private static List<Reading> Read(IEnumerable<decimal> closes, BaselTrafficLightConfig? config = null)
    {
        TrafficLight light = new(config ?? Candles.Config());
        return [.. closes.Select(light.Add)];
    }

    [Theory]
    [InlineData(250, 2)]   // 0.01 x 251 = 2.51
    [InlineData(125, 1)]   // 0.01 x 126 = 1.26
    [InlineData(500, 5)]   // 0.01 x 501 = 5.01
    [InlineData(98, 0)]    // 0.01 x 99 = 0.99: too short for a 99 % forecast
    public void The_rank_is_the_whole_part_of_coverage_times_one_more_than_the_window(int window, int rank) =>
        Assert.Equal(rank, TrafficLight.Rank(window, 0.01m));

    [Fact]
    public void Equal_losses_are_counted_separately()
    {
        decimal[] losses = [0.05m, 0.01m, 0.05m, -0.02m, 0.03m];

        Assert.Equal(0.05m, TrafficLight.KthLargest(losses, 1));
        Assert.Equal(0.05m, TrafficLight.KthLargest(losses, 2));
        Assert.Equal(0.03m, TrafficLight.KthLargest(losses, 3));
        Assert.Equal(-0.02m, TrafficLight.KthLargest(losses, 5));
    }

    [Fact]
    public void The_second_largest_of_250_different_numbers_is_found_in_any_order()
    {
        // 1 to 250 in a scrambled order: 7 shares no factor with 251, so i x 7 mod 251 visits each number once.
        decimal[] losses = [.. Enumerable.Range(1, 250).Select(i => (decimal)(i * 7 % 251))];

        Assert.Equal(250, losses.Distinct().Count());
        Assert.Equal(249m, TrafficLight.KthLargest(losses, 2));
    }

    [Fact]
    public void A_new_loss_beats_the_largest_of_four_in_one_ordering_out_of_five()
    {
        // The reason for the rank: if five different losses are equally likely in every order, the last one is larger
        // than the k-th largest of the first N = 4 with chance k / (N + 1). With k = 1 that is 24 of the 120 orders.
        int orders = 0;
        int exceptions = 0;
        foreach (decimal[] order in Orders([1m, 2m, 3m, 4m, 5m]))
        {
            orders++;
            exceptions += order[4] > TrafficLight.KthLargest(order.Take(4), 1) ? 1 : 0;
        }

        Assert.Equal(120, orders);
        Assert.Equal(24, exceptions);
    }

    private static IEnumerable<decimal[]> Orders(decimal[] values)
    {
        if (values.Length <= 1)
        {
            yield return values;
            yield break;
        }

        for (int i = 0; i < values.Length; i++)
        {
            foreach (decimal[] rest in Orders([.. values[..i], .. values[(i + 1)..]]))
            {
                yield return [values[i], .. rest];
            }
        }
    }

    [Theory]
    [InlineData(0, 3.00, Zone.Green)]
    [InlineData(1, 3.00, Zone.Green)]
    [InlineData(2, 3.00, Zone.Green)]
    [InlineData(3, 3.00, Zone.Green)]
    [InlineData(4, 3.00, Zone.Green)]
    [InlineData(5, 3.40, Zone.Yellow)]
    [InlineData(6, 3.50, Zone.Yellow)]
    [InlineData(7, 3.65, Zone.Yellow)]
    [InlineData(8, 3.75, Zone.Yellow)]
    [InlineData(9, 3.85, Zone.Yellow)]
    [InlineData(10, 4.00, Zone.Red)]
    [InlineData(25, 4.00, Zone.Red)]
    public void The_multiplier_is_the_one_printed_in_the_1996_table(int exceptions, double multiplier, Zone zone)
    {
        Assert.Equal((decimal)multiplier, BaselTable.Multiplier(exceptions));
        Assert.Equal(zone, BaselTable.ZoneOf(exceptions, 250));
        Assert.Equal(Zone.NoRecord, BaselTable.ZoneOf(exceptions, 249));
    }

    [Fact]
    public void The_charge_and_the_weight_of_the_worked_example()
    {
        // Forecasts of 8 % and 12 %, today equal to the average.
        // Green: 3.16227766 x (3 x 0.08 + 3 x 0.12) = 1.897366596, and 1 / 1.897366596 = 0.527046.
        // Red:   3.16227766 x (4 x 0.08 + 4 x 0.12) = 2.529822128, and 1 / 2.529822128 = 0.395285.
        decimal green = TrafficLight.Charge(0.08m, 0.08m, 0.12m, 0.12m, 3m);
        decimal red = TrafficLight.Charge(0.08m, 0.08m, 0.12m, 0.12m, 4m);

        Assert.Equal(1.897366596m, green);
        Assert.Equal(2.529822128m, red);
        Assert.Equal(0.527046m, Math.Round(TrafficLight.WeightFor(green, 0.95m), 6));
        Assert.Equal(0.395285m, Math.Round(TrafficLight.WeightFor(red, 0.95m), 6));
    }

    [Fact]
    public void Todays_forecast_counts_when_it_is_above_the_multiplied_average()
    {
        // 0.30 is above 3 x 0.08 = 0.24, and 0.30 below 3 x 0.12 = 0.36: 3.16227766 x (0.30 + 0.36).
        Assert.Equal(3.16227766m * 0.66m, TrafficLight.Charge(0.30m, 0.08m, 0.30m, 0.12m, 3m));
    }

    [Fact]
    public void The_weight_never_passes_the_largest_exposure()
    {
        Assert.Equal(0.95m, TrafficLight.WeightFor(0.5m, 0.95m));
        Assert.Equal(0.5m, TrafficLight.WeightFor(2m, 0.95m));
    }

    [Fact]
    public void The_stop_is_a_ten_day_loss_away_and_never_more_than_half()
    {
        Assert.Equal(0.158113883m, TrafficLight.StopDistance(0.05m));
        Assert.Equal(0.50m, TrafficLight.StopDistance(0.20m));
    }

    [Fact]
    public void Nothing_is_decided_before_candle_310()
    {
        // Close 1 gives no return. 250 returns take 251 closes and make the first forecast; 60 forecasts take 310.
        List<Reading> readings = Read(Candles.Swing(310));

        Assert.Null(readings[249].Forecast);
        Assert.Equal(1m - (50_000m / 54_000m), readings[250].Forecast);
        Assert.Null(readings[308].Weight);
        Assert.NotNull(readings[309].Weight);
    }

    [Fact]
    public void The_first_250_graded_days_are_charged_as_if_the_record_were_bad()
    {
        List<Reading> readings = Read(Candles.Swing(501));

        // The first forecast is made at close 251 and first graded at close 252, so close 500 is the 249th grade.
        Assert.Equal(249, readings[499].GradedDays);
        Assert.Equal(4.00m, readings[499].Multiplier);
        Assert.Equal(Zone.NoRecord, readings[499].Zone);
        Assert.Equal(250, readings[500].GradedDays);
        Assert.Equal(3.00m, readings[500].Multiplier);
        Assert.Equal(Zone.Green, readings[500].Zone);

        // Every forecast is 2/27. Charge 3.16227766 x 4 x 4/27 = 1.873942, weight 0.533634; with 3, 1.405457 and 0.711512.
        Assert.Equal(0.533634m, Math.Round(readings[499].Weight!.Value, 6));
        Assert.Equal(0.711512m, Math.Round(readings[500].Weight!.Value, 6));
    }

    [Fact]
    public void A_crash_is_graded_against_the_forecast_made_the_day_before()
    {
        // Still days, so the forecast is its least value of 0.1 %. Then 20 % and 30 % down. The first fall is an
        // exception and leaves the 2nd largest loss at 0. The second makes the forecast 20 %, and is an exception too,
        // because it is graded against the 0.1 % that stood before it.
        List<Reading> readings = Read([.. Enumerable.Repeat(100m, 251), 80m, 56m, 56m]);

        Assert.Equal(0.001m, readings[250].Forecast);
        Assert.True(readings[251].Exception);
        Assert.Equal(0.001m, readings[251].Forecast);
        Assert.True(readings[252].Exception);
        Assert.Equal(0.2m, readings[252].Forecast);
        Assert.False(readings[253].Exception);
        Assert.Equal(2, readings[253].Exceptions);
    }

    [Fact]
    public void A_loss_equal_to_the_forecast_is_not_an_exception() =>
        Assert.DoesNotContain(Read(Candles.Swing(501)), r => r.Exception);

    [Fact]
    public void An_exception_leaves_the_record_after_250_graded_days()
    {
        // Close 252 is the first graded day and an exception. It is still there at close 501, the 250th grade, and gone at 502.
        List<Reading> readings = Read([.. Enumerable.Repeat(100m, 251), 80m, .. Enumerable.Repeat(80m, 250)]);

        Assert.Equal(1, readings[500].Exceptions);
        Assert.Equal(0, readings[501].Exceptions);
    }

    [Fact]
    public void The_stressed_forecast_never_falls()
    {
        // Two bad days, then more than 250 still ones: the forecast forgets them, the stressed one does not.
        List<Reading> readings = Read([.. Enumerable.Repeat(100m, 251), 80m, 56m, .. Enumerable.Repeat(56m, 260)]);

        Assert.Equal(0.001m, readings[^1].Forecast);
        Assert.Equal(0.2m, readings[^1].StressedForecast);
    }

    [Fact]
    public void Ten_misses_climb_the_whole_table_and_cut_the_holding_by_a_quarter()
    {
        List<Reading> graded = Read(Candles.TenWorseningFalls());
        List<Reading> ungraded = Read(Candles.TenWorseningFalls(), Candles.Config() with { Rule = HoldingRule.Ungraded });

        decimal[] expected = [3.00m, 3.00m, 3.00m, 3.00m, 3.40m, 3.50m, 3.65m, 3.75m, 3.85m, 4.00m];
        decimal[] steps = [.. graded.Where(r => r.Exception).Select(r => r.Multiplier)];
        Assert.Equal(expected, steps);
        Assert.Equal(6, graded.Count(r => r.MultiplierRose));

        // Same closes, same forecasts, same count. Only the multiplier differs, 4 against 3, so the charge is a third more.
        Assert.Equal(graded[^1].Forecast, ungraded[^1].Forecast);
        Assert.Equal(graded[^1].StressedForecast, ungraded[^1].StressedForecast);
        Assert.Equal(10, ungraded[^1].Exceptions);
        Assert.Equal(3m, ungraded[^1].Multiplier);
        Assert.Equal(0.75m, Math.Round(graded[^1].Weight!.Value / ungraded[^1].Weight!.Value, 10));
    }

    [Fact]
    public void The_ungraded_control_is_the_same_rule_until_the_record_is_complete()
    {
        List<decimal> closes = [.. Candles.Swing(500)];

        Assert.Equal(Read(closes), Read(closes, Candles.Config() with { Rule = HoldingRule.Ungraded, FixedMultiplier = 3.4m }));
    }

    [Fact]
    public void The_volatility_control_divides_its_target_by_the_standard_deviation()
    {
        // 1, 2, 3, 4, 5: mean 3, squares 4 + 1 + 0 + 1 + 4 = 10, divided by 4 is 2.5.
        Assert.Equal(1.5811388300841897m, Math.Round(TrafficLight.Deviation([1m, 2m, 3m, 4m, 5m]), 16));

        // The last 60 days hold thirty falls of 2/27 and thirty rises of 2/25: mean -0.0029630, deviation 0.0776872.
        Reading last = Read(Candles.Swing(400), Candles.Config() with { Rule = HoldingRule.Volatility, VolatilityTarget = 0.02m })[^1];
        Assert.Equal(0.257443m, Math.Round(last.Weight!.Value, 6));
        Assert.False(last.MultiplierRose);
    }

    [Theory]
    [InlineData(0.0, 0.0)]
    [InlineData(4.0, 2.0)]
    [InlineData(0.0001, 0.01)]
    [InlineData(144.0, 12.0)]
    public void The_square_root_of_a_square_is_exact(double value, double root) =>
        Assert.Equal((decimal)root, Math.Round(TrafficLight.SquareRoot((decimal)value), 20));

    [Fact]
    public void A_restored_rule_goes_on_as_if_it_had_never_stopped()
    {
        List<decimal> closes = [.. Candles.TenWorseningFalls()];
        List<Reading> whole = Read(closes);

        TrafficLight first = new(Candles.Config());
        foreach (decimal close in closes.Take(513))
        {
            first.Add(close);
        }

        TrafficLight second = new(Candles.Config());
        second.Restore(first.Snapshot());

        Assert.Equal(whole.Skip(513), closes.Skip(513).Select(second.Add).ToList());
    }

    [Fact]
    public void Settings_that_cannot_work_are_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new TrafficLight(Candles.Config() with { VarWindow = 98 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TrafficLight(Candles.Config() with { AverageDays = 251 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TrafficLight(Candles.Config() with { MaxExposure = 1.5m }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TrafficLight(Candles.Config() with { Coverage = 0m }));
    }
}
