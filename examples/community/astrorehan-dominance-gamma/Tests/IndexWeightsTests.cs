using Xunit;

namespace Astrorehan.DominanceGamma.Tests;

public sealed class IndexWeightsTests
{
    private const int Day = 40;
    private static readonly DominanceGammaConfig Config = new() { FitHours = 240, FitNeeded = 0.8, TurnoverDays = 5, TurnoverNeeded = 5, Candidates = 4 };

    /// <summary>Prices that move differently for every coin and never repeat a step.</summary>
    internal static double Price(int coin, int hour) => 100d + (10d * Math.Sin((hour * (0.11 + (0.037 * coin))) + coin)) + (3d * Math.Cos(hour * (0.53 + (0.071 * coin))));

    /// <summary>Six coins with falling turnover. The index holds 60% of coin 1, 30% of coin 2, 0.1% of coin 3 and 9.9% of coin 5, which trades too little to be a candidate.</summary>
    private static (PriceHistory Index, PriceHistory Btc, PriceHistory[] Coins) World(int lastHour, int changedAfter = int.MaxValue, int missingHour = 0)
    {
        PriceHistory index = new("INDEX", Config);
        PriceHistory btc = new("BTCUSDT", Config);
        PriceHistory[] coins = [.. Enumerable.Range(1, 6).Select(i => new PriceHistory($"C{i}USDT", Config))];
        double level = 1000d;
        double[] weights = [0.6, 0.3, 0.001, 0d, 0.099, 0d];
        for (int hour = (Day * 24) - 300; hour <= lastHour; hour++)
        {
            double shock = hour > changedAfter ? 1.5 : 1d;
            double sum = 0d;
            for (int i = 0; i < coins.Length; i++)
            {
                sum += weights[i] * Price(0, hour) / Price(0, hour - 1) / (Price(i + 1, hour) / Price(i + 1, hour - 1));
                if (i != 1 || hour != missingHour)
                {
                    coins[i].Add(hour, Price(i + 1, hour) * shock, 1000d - (100d * i));
                }
            }

            level *= sum;
            index.Add(hour, level * shock, 0d);
            btc.Add(hour, Price(0, hour), 5000d);
        }

        return (index, btc, coins);
    }

    [Fact]
    public void Finds_what_the_index_holds_and_leaves_out_what_is_tiny()
    {
        (PriceHistory index, PriceHistory btc, PriceHistory[] coins) = World(Day * 24);

        SortedDictionary<string, double>? weights = IndexWeights.Recover(index, btc, coins, Day, Config with { Candidates = 6 });

        Assert.NotNull(weights);
        Assert.Equal(["C1USDT", "C2USDT", "C5USDT"], weights.Keys);
        Assert.Equal(0.6, weights["C1USDT"], 6);
        Assert.Equal(0.3, weights["C2USDT"], 6);
        Assert.Equal(0.099, weights["C5USDT"], 6);
    }

    [Fact]
    public void Only_the_most_traded_coins_are_considered()
    {
        (PriceHistory index, PriceHistory btc, PriceHistory[] coins) = World(Day * 24);

        SortedDictionary<string, double>? weights = IndexWeights.Recover(index, btc, coins, Day, Config);

        Assert.NotNull(weights);
        Assert.DoesNotContain("C5USDT", weights.Keys);
    }

    [Fact]
    public void Hours_after_midnight_change_nothing()
    {
        (PriceHistory index, PriceHistory btc, PriceHistory[] coins) = World(Day * 24);
        (PriceHistory laterIndex, PriceHistory laterBtc, PriceHistory[] laterCoins) = World((Day * 24) + 12, changedAfter: Day * 24);

        Assert.Equal(IndexWeights.Recover(index, btc, coins, Day, Config), IndexWeights.Recover(laterIndex, laterBtc, laterCoins, Day, Config));
    }

    [Fact]
    public void A_coin_with_a_missing_hour_is_no_candidate()
    {
        (PriceHistory index, PriceHistory btc, PriceHistory[] coins) = World(Day * 24, missingHour: (Day * 24) - 50);

        SortedDictionary<string, double>? weights = IndexWeights.Recover(index, btc, coins, Day, Config);

        Assert.NotNull(weights);
        Assert.DoesNotContain("C2USDT", weights.Keys);
    }

    [Fact]
    public void Too_little_history_gives_no_weights()
    {
        (PriceHistory index, PriceHistory btc, PriceHistory[] coins) = World(Day * 24);

        Assert.Null(IndexWeights.Recover(index, btc, coins, Day, Config with { FitNeeded = 1d }));
    }

    [Fact]
    public void Weights_that_would_be_negative_are_zero()
    {
        double[] a = [1d, 2d, 3d, 4d];
        double[] b = [1d, -1d, 1d, -1d];
        // 2a - 0.5b. Without the limit the answer is 2 and -0.5.
        double[] target = [.. a.Zip(b, (x, y) => (2d * x) - (0.5 * y))];

        double[] weights = IndexWeights.NonNegativeLeastSquares([a, b], target);

        Assert.Equal(0d, weights[1]);
        Assert.Equal(a.Zip(target, (x, y) => x * y).Sum() / a.Sum(x => x * x), weights[0], 9);
    }
}
