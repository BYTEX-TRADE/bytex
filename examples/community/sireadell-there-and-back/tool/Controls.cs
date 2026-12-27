using static Sireadell.ThereAndBack.Tool.Program;

namespace Sireadell.ThereAndBack.Tool;

/// <summary>Placebos and comparisons that need many runs or knowledge of the end. They run in the replay, on the coins of the submitted run.</summary>
internal static class Controls
{
    public static int Run(Dictionary<string, string> options)
    {
        Market market = Market.Read(Need(options, "catalog"), Ranking.Top(Need(options, "list"), Number(options, "top", 10)));
        int seed = Number(options, "seed", 20240101);
        Plan rule = new();
        Plan never = rule with { Trigger = "never" };
        Replica mine = Replica.Run(market, rule);
        Row("the rule", mine.Performance(rule.Balance));
        Replica still = Replica.Run(market, never);
        Row("untouched", still.Performance(rule.Balance));
        Row($"BTC, bought and held", All(market));
        Row($"held, same average part in coins", Matched(market, mine));

        Random random = new(seed);
        int times = mine.Banked.Count - 1;
        List<Performance> days = [];
        for (int i = 0; i < Number(options, "random", 100); i++)
        {
            HashSet<int> chosen = [];
            while (chosen.Count < times)
            {
                chosen.Add(random.Next(2, mine.DecisionDays));
            }

            days.Add(Replica.Run(market, rule with { Trigger = "days", Days = chosen }).Performance(rule.Balance));
        }

        Spread($"{times} rebalances on random days", days, mine.Performance(rule.Balance));
        List<Performance> shuffles = [];
        for (int i = 0; i < Number(options, "shuffles", 200); i++)
        {
            shuffles.Add(Replica.Run(Shuffled(market, random), rule).Performance(rule.Balance));
        }

        Spread($"days in random order, same last prices", shuffles, mine.Performance(rule.Balance));
        Print($"without one coin          rule %  drawdown %  untouched %  drawdown %");
        for (int c = 0; c < market.Coins.Length; c++)
        {
            Market part = market.Only([.. Enumerable.Range(0, market.Coins.Length).Where(k => k != c)]);
            Performance a = Replica.Run(part, rule).Performance(rule.Balance);
            Performance b = Replica.Run(part, never).Performance(rule.Balance);
            Print($"  {market.Coins[c],-20} {a.ReturnPercent,9:0.00}  {a.DrawdownPercent,10:0.00}  {b.ReturnPercent,11:0.00}  {b.DrawdownPercent,10:0.00}");
        }

        return 0;
    }

    private static void Row(string name, Performance p) => Print($"{name,-34} return {p.ReturnPercent,8:0.00} %  max drawdown {p.DrawdownPercent,6:0.00} %  ln return / drawdown {p.Ratio,6:0.00}");

    private static void Spread(string name, List<Performance> all, Performance rule)
    {
        decimal[] v = [.. all.Select(p => p.ReturnPercent).Order()];
        Print($"{name}: {v.Length} runs, return {v[v.Length / 20]:0.00} % / {v[v.Length / 2]:0.00} % / {v[v.Length * 19 / 20]:0.00} % at the 5th, 50th and 95th percentile; the rule is above {v.Count(r => r < rule.ReturnPercent)} of them");
    }

    /// <summary>Everything in Bitcoin at the first open, for the same cost.</summary>
    private static Performance All(Market market)
    {
        int btc = Array.IndexOf(market.Coins, "BTC");
        decimal[][] close = market.Carried();
        return Performance.Of(1m, close.Skip(1).Select(r => r[btc] / market.Open[1][btc] / 1.0015m));
    }

    /// <summary>
    /// The basket bought once and held, with the starting part in coins that gives the rule's average part over the run.
    /// That part can only be known at the end.
    /// </summary>
    private static Performance Matched(Market market, Replica rule)
    {
        decimal[] basket = [.. market.Carried().Skip(1).Select(r => r.Select((p, c) => p / market.Open[1][c]).Average())];
        decimal target = rule.InCoins.Skip(1).Average();
        decimal low = 0m, high = 1m;
        for (int i = 0; i < 60; i++)
        {
            decimal x = (low + high) / 2m;
            decimal average = basket.Average(b => x * b / (1m - x + (x * b)));
            (low, high) = average < target ? (x, high) : (low, x);
        }

        return Performance.Of(1m, basket.Select(b => (1m - low + (low * b)) * (1m - (0.0015m * low))));
    }

    /// <summary>
    /// The same daily changes of all coins together in another order. Every coin ends where it ended, on another road.
    /// </summary>
    internal static Market Shuffled(Market market, Random random)
    {
        decimal[][] close = market.Carried();
        int[] order = [.. Enumerable.Range(2, close.Length - 2)];
        for (int i = order.Length - 1; i > 0; i--)
        {
            int j = random.Next(i + 1);
            (order[i], order[j]) = (order[j], order[i]);
        }

        decimal[][] road = [close[0], close[1], .. close[2..]];
        for (int t = 2; t < road.Length; t++)
        {
            int day = order[t - 2];
            road[t] = [.. road[t - 1].Select((p, c) => p * close[day][c] / close[day - 1][c])];
        }

        // A day opens where the last one closed. Volumes are left out, and so is the day on which a market ended.
        decimal[][] open = [market.Open[0], market.Open[1], .. road[1..^1]];
        decimal[][] volume = [.. road.Select(r => r.Select(_ => 1_000_000_000_000_000m).ToArray())];
        return market with { Open = open, Close = road, Volume = volume };
    }
}
