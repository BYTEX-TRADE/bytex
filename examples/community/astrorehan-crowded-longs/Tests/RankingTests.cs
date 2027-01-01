using Xunit;

namespace Astrorehan.CrowdedLongs.Tests;

public sealed class RankingTests
{
    // Three coins, one per side, one day of everything: small enough to work out by hand.
    private static readonly CrowdedLongsConfig Small = new()
    {
        UniverseSize = 3,
        UniverseDays = 2,
        PerSide = 1,
        RecentDays = 1,
        RecentNeeded = 1,
        BaselineDays = 3,
        BaselineNeeded = 3,
        MinimumRanked = 3,
        VolatilityDays = 3,
        VolatilityNeeded = 3,
    };

    private static CoinHistory Coin(string symbol, double turnover, params double[] ratios)
    {
        CoinHistory coin = new(symbol);
        double[] closes = [100, 110, 100, 110];
        for (int day = 0; day < closes.Length; day++)
        {
            coin.AddDay(day, closes[day], turnover);
        }

        for (int i = 0; i < ratios.Length; i++)
        {
            coin.AddRatio(CrowdRatio.Accounts, i + 1, ratios[i]);
            coin.AddRatio(CrowdRatio.TopTraderPositions, i + 1, ratios[i]);
        }

        return coin;
    }

    [Fact]
    public void A_coin_is_compared_with_its_own_past_and_not_with_the_level_of_the_others()
    {
        // AAA always has far more longs than BBB, but today it has fewer than usual and BBB has more than usual.
        CoinHistory[] coins = [Coin("AAA", 1000, 4, 4, 3), Coin("BBB", 1000, 1, 1, 2), Coin("CCC", 1000, 2, 2, 2)];

        IReadOnlyDictionary<string, double> weights = Ranking.Weights(coins, 3, Small);

        Assert.Equal(1, weights["AAA"], 12);
        Assert.Equal(-1, weights["BBB"], 12);
        Assert.Equal(2, weights.Count);
    }

    [Fact]
    public void Only_the_most_traded_coins_are_ranked()
    {
        CoinHistory[] coins = [Coin("AAA", 1000, 4, 4, 3), Coin("BBB", 1000, 1, 1, 2), Coin("CCC", 1000, 2, 2, 2), Coin("DDD", 999, 1, 1, 9)];

        Assert.DoesNotContain("DDD", Ranking.Weights(coins, 3, Small).Keys);
    }

    [Fact]
    public void Nothing_is_held_when_too_few_coins_can_be_ranked()
    {
        CoinHistory[] coins = [Coin("AAA", 1000, 4, 4, 3), Coin("BBB", 1000, 1, 1, 2), Coin("CCC", 1000, 2)];

        Assert.Empty(Ranking.Weights(coins, 3, Small));
    }

    [Fact]
    public void A_day_without_trading_takes_the_coin_out_of_the_ranking()
    {
        CoinHistory coin = Coin("AAA", 1000);

        Assert.Equal(1000, coin.AverageTurnover(3, 4), 9);
        Assert.True(double.IsNaN(coin.AverageTurnover(4, 4)));
    }

    [Fact]
    public void Volatility_is_the_sample_deviation_of_log_returns()
    {
        // Returns are +r, -r, +r with r = ln 1.1. Mean r/3, squared deviations 4/9, 16/9, 4/9 of r squared, over two.
        Assert.Equal(Math.Log(1.1) * Math.Sqrt(24.0 / 9 / 2), Coin("AAA", 1000).Volatility(3, 3, 3), 12);
    }

    [Fact]
    public void Equal_values_share_their_average_rank()
    {
        IReadOnlyDictionary<string, double> ranks = Ranking.PercentileRanks(new Dictionary<string, double> { ["A"] = 5, ["B"] = 1, ["C"] = 5, ["D"] = 9 });

        Assert.Equal(0.25, ranks["B"], 12);
        Assert.Equal(0.625, ranks["A"], 12);
        Assert.Equal(0.625, ranks["C"], 12);
        Assert.Equal(1, ranks["D"], 12);
    }
}
