using Xunit;

namespace TakerFlowRotation.Tests;

public class RankingTests
{
    [Fact]
    public void The_score_is_the_average_share_bought_less_a_half()
    {
        FlowHistory flow = new(3);
        Add(flow, 10, 60m, 40m);   // 0.60
        Add(flow, 11, 30m, 70m);   // 0.30
        Add(flow, 12, 90m, 10m);   // 0.90

        Assert.Equal(0.10m, flow.Imbalance(12, 3));   // (0.60 + 0.30 + 0.90) / 3 - 0.50
        Assert.Equal(0.40m, flow.Imbalance(12, 1));
        Assert.Equal(100m, flow.AverageVolume(12, 3));
    }

    [Fact]
    public void A_missing_day_makes_a_coin_unrankable_until_it_has_left_the_window()
    {
        FlowHistory flow = new(3);
        Add(flow, 10, 1m, 1m);
        Add(flow, 12, 1m, 1m);
        Assert.Null(flow.AverageVolume(12, 3));
        Assert.Null(flow.Imbalance(12, 2));

        Add(flow, 13, 1m, 1m);
        Assert.Null(flow.AverageVolume(13, 3));

        Add(flow, 14, 1m, 1m);
        Assert.Equal(2m, flow.AverageVolume(14, 3));
    }

    [Fact]
    public void A_day_with_only_one_side_reported_counts_as_missing()
    {
        FlowHistory flow = new(2);
        flow.AddBuying(5, 10m);
        Assert.False(flow.Traded(5));
        flow.AddSelling(5, 10m);
        Assert.True(flow.Traded(5));
        Assert.False(flow.Traded(7));   // the same slot, a different day
    }

    [Fact]
    public void The_universe_is_the_most_traded_and_ties_go_by_name()
    {
        Candidate[] coins = [new("C", 5m, 0m), new("B", 9m, 0m), new("A", 5m, 0m), new("D", 1m, 0m)];
        Assert.Equal(["B", "A", "C"], Ranking.MostTraded(coins, 3).Select(c => c.Symbol));
    }

    [Fact]
    public void The_strongest_buying_is_long_and_the_weakest_is_short()
    {
        Candidate[] coins = [new("A", 1m, -0.02m), new("B", 1m, 0.03m), new("C", 1m, 0.01m), new("D", 1m, -0.01m), new("E", 1m, 0m)];
        (IReadOnlyList<Candidate> longs, IReadOnlyList<Candidate> shorts) = Ranking.Split(coins, 2);
        Assert.Equal(["B", "C"], longs.Select(c => c.Symbol));
        Assert.Equal(["D", "A"], shorts.Select(c => c.Symbol));
        Assert.Empty(Ranking.Split(coins, 3).Longs);
    }

    [Fact]
    public void The_placebo_deals_out_the_same_scores_and_repeats()
    {
        Candidate[] coins = [.. Enumerable.Range(0, 40).Select(i => new Candidate($"C{i:00}", 1m, i))];
        IReadOnlyList<Candidate> once = Ranking.Shuffle(coins, 7, 100);
        Assert.Equal(once, Ranking.Shuffle(coins, 7, 100));
        Assert.NotEqual(once, Ranking.Shuffle(coins, 8, 100));
        Assert.NotEqual(once, Ranking.Shuffle(coins, 7, 107));
        Assert.Equal(coins.Select(c => c.Score), once.Select(c => c.Score).Order());
        Assert.Equal(coins.Select(c => c.Symbol), once.Select(c => c.Symbol));
    }

    private static void Add(FlowHistory flow, long day, decimal buying, decimal selling)
    {
        flow.AddBuying(day, buying);
        flow.AddSelling(day, selling);
    }
}
