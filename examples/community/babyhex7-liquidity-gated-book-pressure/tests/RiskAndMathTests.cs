using Babyhex7.LiquidityGatedBookPressure;

namespace Babyhex7.LiquidityGatedBookPressure.Tests;

public sealed class RiskAndMathTests
{
    private static readonly DateTimeOffset T0 = new(2024, 1, 1, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Square_root_of_two_matches_the_published_constant()
    {
        // sqrt(2) = 1.41421356237309504880168872420969807856967187537694...
        Assert.Equal(1.4142135623730950488016887242m, DecimalMathEx.Sqrt(2m));
        Assert.Equal(12m, DecimalMathEx.Sqrt(144m));
        Assert.Equal(0.1m, DecimalMathEx.Sqrt(0.01m));
        Assert.Equal(0m, DecimalMathEx.Sqrt(0m));
    }

    [Fact]
    public void Sample_standard_deviation_uses_n_minus_one()
    {
        // {1, 3, 5}: mean 3, squared deviations 4 + 0 + 4 = 8, 8 / (3 - 1) = 4, root 2.
        Assert.Equal(2m, DecimalMathEx.StdDev([1m, 3m, 5m]));
        Assert.Equal(0m, DecimalMathEx.StdDev([7m]));
    }

    [Fact]
    public void Median_takes_the_middle_value_or_the_mean_of_the_two_middle_values()
    {
        Assert.Equal(3m, DecimalMathEx.Median([5m, 1m, 3m]));
        Assert.Equal(2.5m, DecimalMathEx.Median([4m, 1m, 3m, 2m]));
        Assert.Equal(0m, DecimalMathEx.Median([]));
    }

    [Fact]
    public void The_session_halts_once_realized_losses_reach_the_limit()
    {
        RiskGovernor governor = new(sessionLossLimit: 0.015m, lossStreakForCooldown: 5, cooldown: TimeSpan.FromMinutes(60));
        governor.StartSession(100_000m);

        governor.RecordTrade(-1_000m, T0);
        Assert.Null(governor.Refusal(T0));

        // -1,500 is exactly 1.5% of 100,000.
        governor.RecordTrade(-500m, T0);
        Assert.True(governor.SessionHalted);
        Assert.Equal("session loss limit reached", governor.Refusal(T0.AddHours(5)));

        governor.StartSession(98_500m);
        Assert.Null(governor.Refusal(T0.AddHours(5)));
    }

    [Fact]
    public void A_losing_streak_starts_a_cooldown_that_ends_on_time()
    {
        RiskGovernor governor = new(sessionLossLimit: 0.5m, lossStreakForCooldown: 2, cooldown: TimeSpan.FromMinutes(60));
        governor.StartSession(100_000m);

        governor.RecordTrade(-10m, T0);
        governor.RecordTrade(-10m, T0.AddMinutes(1));

        Assert.Equal("cooling down after a losing streak", governor.Refusal(T0.AddMinutes(30)));
        Assert.Null(governor.Refusal(T0.AddMinutes(61)));
    }

    [Fact]
    public void A_winning_trade_resets_the_streak()
    {
        RiskGovernor governor = new(sessionLossLimit: 0.5m, lossStreakForCooldown: 2, cooldown: TimeSpan.FromMinutes(60));
        governor.StartSession(100_000m);

        governor.RecordTrade(-10m, T0);
        governor.RecordTrade(25m, T0.AddMinutes(1));
        governor.RecordTrade(-10m, T0.AddMinutes(2));

        Assert.Equal(1, governor.LossStreak);
        Assert.Null(governor.Refusal(T0.AddMinutes(3)));
    }
}
