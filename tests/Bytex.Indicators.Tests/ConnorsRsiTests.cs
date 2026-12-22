using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Connors RSI = (RSI(rsiPeriod) + RSI(streak, streakPeriod) + PercentRank(ROC(1), rankPeriod)) / 3,
// conventionally (3, 2, 100). The streak is the signed run length of up/down closes; the percent rank is
// where the latest one-bar move sits among the rankPeriod moves before it.
public class ConnorsRsiTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // Periods (2, 2, 3), prices 10 11 10 12 11.
        // RSI(2) on changes +1 -1 +2 -1 ends at avgGain 0.625 / avgLoss 0.625 -> 50
        // Streaks +1 -1 +1 -1, RSI(2) on their changes -2 +2 -2 ends at 25.
        // ROC(1) +10% -9.09% +20% -8.33%: the last move ranks above one of the three before it -> 33.333...
        // CRSI = (50 + 25 + 33.333...) / 3 = 36.111...
        ConnorsRsi crsi = new(rsiPeriod: 2, streakPeriod: 2, rankPeriod: 3);
        foreach (decimal close in new[] { 10m, 11m, 10m, 12m })
        {
            crsi.UpdateRaw(close);
            Assert.False(crsi.IsInitialized);
        }

        crsi.UpdateRaw(11m);

        Assert.True(crsi.IsInitialized);
        Check.Close(50m, crsi.RsiValue, 0.0000000001m);
        Check.Close(25m, crsi.StreakRsiValue, 0.0000000001m);
        Check.Close(100m / 3m, crsi.PercentRankValue, 0.0000000001m);
        Check.Close((50m + 25m + 100m / 3m) / 3m, crsi.Value, 0.0000000001m);
    }

    [Fact]
    public void A_relentless_rise_pins_every_component_at_the_top()
    {
        ConnorsRsi crsi = new(rsiPeriod: 3, streakPeriod: 2, rankPeriod: 5);
        for (int i = 0; i < 12; i++)
        {
            crsi.UpdateRaw(100m + i);
        }

        Assert.True(crsi.IsInitialized);
        Check.Close(100m, crsi.RsiValue, 0.0000000001m);
        Check.Close(100m, crsi.StreakRsiValue, 0.0000000001m);
        // Each +1 move is a smaller percentage than the one before, so it ranks below all of them.
        Check.Close(0m, crsi.PercentRankValue, 0.0000000001m);
        Check.Close(200m / 3m, crsi.Value, 0.0000000001m);
    }

    [Fact]
    public void Values_match_the_naive_reference_on_a_long_series()
    {
        decimal[] closes = Series.Closes;
        ConnorsRsi crsi = new(rsiPeriod: 3, streakPeriod: 2, rankPeriod: 20);
        RelativeStrengthIndex rsi = new(3);
        RelativeStrengthIndex streakRsi = new(2);
        List<decimal> rocs = [];
        int streak = 0;

        for (int i = 0; i < closes.Length; i++)
        {
            crsi.UpdateRaw(closes[i]);
            rsi.UpdateRaw(closes[i]);
            if (i == 0)
            {
                continue;
            }

            decimal change = closes[i] - closes[i - 1];
            streak = change > 0m ? Math.Max(streak, 0) + 1 : change < 0m ? Math.Min(streak, 0) - 1 : 0;
            streakRsi.UpdateRaw(streak);
            decimal roc = change / closes[i - 1] * 100m;
            decimal rank = rocs.TakeLast(20).Count(r => r < roc) * 100m / Math.Min(rocs.Count, 20);
            rocs.Add(roc);

            if (crsi.IsInitialized)
            {
                Check.Close((rsi.Value + streakRsi.Value + rank) / 3m, crsi.Value, 0.000000001m);
            }
        }
    }

    [Fact]
    public void Reset_returns_it_to_uninitialized()
    {
        ConnorsRsi crsi = new(rsiPeriod: 2, streakPeriod: 2, rankPeriod: 3);
        foreach (decimal close in new[] { 10m, 11m, 10m, 12m, 11m })
        {
            crsi.UpdateRaw(close);
        }

        Assert.True(crsi.IsInitialized);
        crsi.Reset();
        Assert.False(crsi.IsInitialized);
        Assert.False(crsi.HasInputs);
        Check.Close(0m, crsi.Value);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void A_non_positive_price_is_refused_before_any_state_moves(decimal price)
    {
        // The percent-rank component divides by the previous price; zero or negative prices have no
        // meaningful rate of change and must not enter the streak or the rank window.
        ConnorsRsi crsi = new(rsiPeriod: 2, streakPeriod: 2, rankPeriod: 3);
        crsi.UpdateRaw(10m);

        Assert.Throws<ArgumentOutOfRangeException>(() => crsi.UpdateRaw(price));
        Assert.False(crsi.IsInitialized);
    }
}
