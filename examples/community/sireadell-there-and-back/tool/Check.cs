using static Sireadell.ThereAndBack.Tool.Program;

namespace Sireadell.ThereAndBack.Tool;

/// <summary>Works a saved run out again from its candles and settings, and says whether the Engine's figures hold.</summary>
internal static class Check
{
    public static int Run(Dictionary<string, string> options)
    {
        SavedRun saved = SavedRun.Read(Need(options, "config"), Need(options, "result"));
        Market market = Market.Read(Need(options, "catalog"), saved.Coins, saved.End);
        Replica run = Replica.Run(market, saved.Plan);
        bool passed = Same(saved, market, run);
        if (saved.Plan is { Split: "squareRoot" } && saved.Plan.Trigger != "never")
        {
            passed &= Promise(market, saved.Plan, run);
        }

        Report(market, saved.Plan, run);
        return passed ? 0 : 1;
    }

    /// <summary>True when the saved run and the replay made the same fills and stood at the same value on every day.</summary>
    internal static bool Same(SavedRun saved, Market market, Replica run)
    {
        (long, string, decimal, decimal)[] mine = [.. run.Fills.Select(f => (market.Days[f.Day], market.Coins[f.Coin], f.Change, f.Price)).Order()];
        (long, string, decimal, decimal)[] theirs = [.. saved.Fills.Select(f => (f.At, f.Coin, f.Change, f.Price)).Order()];
        decimal gap = 0m;
        int compared = 0;
        for (int t = 0; t < market.Days.Length; t++)
        {
            if (saved.Equity.TryGetValue(market.Days[t], out decimal engine))
            {
                gap = Math.Max(gap, Math.Abs(engine - run.Equity[t]));
                compared++;
            }
        }

        bool passed = Say(mine.SequenceEqual(theirs), $"fills: {theirs.Length} by the Engine, {mine.Length} by the replay, all the same day, coin, amount and price");
        passed &= Say(compared == market.Days.Length && gap <= 0.01m, $"account value: {compared} of {market.Days.Length} days compared, largest gap {gap:0.00000000} USDT");
        Print($"orders not filled in full: {saved.Unfilled}; cut to a tenth of the day's volume: {run.Cut}");
        return passed;
    }

    /// <summary>The proof, held against the run. It cannot fail unless the proof or the code is wrong.</summary>
    internal static bool Promise(Market market, Plan plan, Replica run)
    {
        // Lots and the minimum order leave the shares a little off, and an order fills at the open after the close that
        // decided it. What that can do is far below a hundredth of a percent.
        bool passed = Say(run.Growing.Min() >= 0.9999m, $"harvest at every close: never below zero (smallest {100m * (run.Growing.Min() - 1m):0.0000} %)");
        decimal opening = run.Banked[0].Kept, closest = decimal.MaxValue;
        decimal steps = 1m;
        int next = 1;
        for (int t = run.Banked[0].Day; t < run.Equity.Length; t++)
        {
            for (; next < run.Banked.Count && run.Banked[next].Day <= t; next++)
            {
                steps *= 1m + plan.MinHarvest;
            }

            closest = Math.Min(closest, run.Equity[t] / (plan.Balance * opening * run.Floor[t] * steps));
        }

        if (plan.Trigger == "harvest")
        {
            passed &= Say(closest >= 0.9999m, $"account >= opening balance x average root x {1m + plan.MinHarvest} ^ rebalances, less the opening cost: on every day (closest {100m * (closest - 1m):0.0000} % above)");
            Print($"smallest amount banked by a rebalance, after its cost: {100m * ((run.Banked.Count > 1 ? run.Banked.Skip(1).Min(b => b.Harvest * b.Kept) : 1m) - 1m):0.000} %");
        }

        decimal[][] prices = market.Carried();
        Pools pools = new(plan.Balance, run.First);
        decimal apart = 0m;
        for (int t = run.Banked[0].Day; t < prices.Length; t++)
        {
            apart = Math.Max(apart, Math.Abs(pools.Move(prices[t]) - (plan.Balance * run.Floor[t])));
        }

        passed &= Say(apart <= 0.000001m, $"floor = value of liquidity pools without fees, one for each of the coins ({market.Coins.Length}): on every day (largest gap {apart:0.0000000000} USDT)");
        Print($"the pools end at {plan.Balance * run.Floor[^1]:0.00} USDT; traders who bring them to the market once a day would have earned {pools.Lost:0.00} USDT from them");
        return passed;
    }

    private static void Report(Market market, Plan plan, Replica run)
    {
        Performance whole = run.Performance(plan.Balance);
        double years = (market.Days[^1] - market.Days[0]) / (365.25 * 86_400e9);
        Print($"final value {run.Equity[^1]:0.00} USDT, return {whole.ReturnPercent:0.00} %, a year {100 * (Math.Pow((double)whole.Multiple, 1 / years) - 1):0.00} %, max drawdown {whole.DrawdownPercent:0.00} %, ln return / drawdown {whole.Ratio:0.00}");
        Print($"rebalances {run.Banked.Count - 1}, fills {run.Fills.Count}, costs {run.Fills.Sum(f => f.Fee):0.00} USDT, coins {100m * run.InCoins.Skip(1).Average():0.0} % of the account on average, largest coin {100m * run.LargestCoin:0.0} %");
        if (plan.Split != "squareRoot")
        {
            return;
        }

        // An untouched basket has a harvest too, the one that it never takes.
        (double harvest, double cost) = Split(run);
        double floor = Math.Log((double)run.Floor[^1]);
        Print($"logarithms: account {Math.Log((double)whole.Multiple):0.0000} = floor {floor:0.0000} (x {run.Floor[^1]:0.000}) + harvest {harvest:0.0000} - costs {cost:0.0000}, off by {Math.Abs(Math.Log((double)whole.Multiple) - floor - harvest + cost):0.0E+0}");
        Print($"coin     first price    last price  times   root");
        decimal[] last = market.Carried()[^1];
        for (int c = 0; c < market.Coins.Length; c++)
        {
            Print($"{market.Coins[c],-6} {run.First[c],13:G8} {last[c],13:G8} {last[c] / run.First[c],6:0.000} {Replica.Root(last[c] / run.First[c], 2),6:0.000}{(market.Close[^1][c] == 0m ? "  market ended" : "")}");
        }

        Print($"year  return %  max drawdown %  rebalances  floor %");
        for (int from = 0; from < market.Days.Length;)
        {
            int year = Year(market.Days[from]);
            int to = from;
            while (to < market.Days.Length && Year(market.Days[to]) == year)
            {
                to++;
            }

            if (from > 0)
            {
                Performance p = Performance.Of(run.Equity[from - 1], run.Equity[from..to]);
                Print($"{year}  {p.ReturnPercent,8:0.00}  {p.DrawdownPercent,14:0.00}  {run.Banked.Skip(1).Count(b => b.Day >= from && b.Day < to),10}  {100m * ((run.Floor[to - 1] / run.Floor[from - 1]) - 1m),7:0.00}");
            }

            from = to;
        }
    }

    /// <summary>All harvests and all costs of a run, in logarithms. The last harvest is the one still growing at the end.</summary>
    internal static (double Harvest, double Cost) Split(Replica run) => (
        run.Banked.Sum(b => Math.Log((double)b.Harvest)) + Math.Log((double)run.Growing[^1]),
        -run.Banked.Sum(b => Math.Log((double)b.Kept)));

    /// <summary>A candle is stamped at its end, so the one stamped at midnight on 1 January belongs to the year before.</summary>
    private static int Year(long at) => DateTimeOffset.FromUnixTimeMilliseconds((at / 1_000_000L) - 1).UtcDateTime.Year;
}
