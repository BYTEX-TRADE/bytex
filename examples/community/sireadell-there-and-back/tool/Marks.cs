using static Sireadell.ThereAndBack.Tool.Program;

namespace Sireadell.ThereAndBack.Tool;

/// <summary>Judges the eight pass marks from the saved runs of the Engine and from the random baskets.</summary>
internal static class Marks
{
    public static int Run(Dictionary<string, string> options)
    {
        string config = Need(options, "config");
        SavedRun saved = SavedRun.Read(config, Need(options, "rule"));
        SavedRun still = SavedRun.Read(config, Need(options, "untouched"));
        Performance rule = Of(saved);
        Performance untouched = Of(still);
        Print($"rule       return {rule.ReturnPercent,8:0.00} %  max drawdown {rule.DrawdownPercent,6:0.00} %  ln return / drawdown {rule.Ratio:0.00}");
        Print($"untouched  return {untouched.ReturnPercent,8:0.00} %  max drawdown {untouched.DrawdownPercent,6:0.00} %  ln return / drawdown {untouched.Ratio:0.00}");

        Market market = Market.Read(Need(options, "catalog"), saved.Coins);
        Replica run = Replica.Run(market, saved.Plan);
        bool proof = Check.Same(saved, market, run) & Check.Same(still, market, Replica.Run(market, saved.Plan with { Trigger = "never" })) & Check.Promise(market, saved.Plan, run);

        decimal[] last = market.Carried()[^1];
        int best = Enumerable.Range(0, last.Length).MaxBy(c => last[c] / run.First[c]);
        Market rest = market.Only([.. Enumerable.Range(0, last.Length).Where(c => c != best)]);
        Performance without = Replica.Run(rest, saved.Plan).Performance(saved.Plan.Balance);
        Performance withoutStill = Replica.Run(rest, saved.Plan with { Trigger = "never" }).Performance(saved.Plan.Balance);
        (double harvest, double cost) = Check.Split(run);
        (Performance Rule, Performance Untouched, int Ended)[] all = [.. Baskets.Read(Need(options, "baskets"))];
        decimal higher = 100m * all.Count(b => b.Rule.Multiple > b.Untouched.Multiple) / all.Length;
        decimal calmer = 100m * all.Count(b => b.Rule.Drawdown < b.Untouched.Drawdown) / all.Length;

        bool[] marks =
        [
            Say(rule.Drawdown <= 0.60m, $"mark 1: maximum drawdown at most 60 % ({rule.DrawdownPercent:0.00} %)"),
            Say(rule.Drawdown < untouched.Drawdown, $"mark 2: maximum drawdown below the untouched basket's ({rule.DrawdownPercent:0.00} % against {untouched.DrawdownPercent:0.00} %)"),
            Say(rule.Beats(untouched), $"mark 3: ln return / drawdown above the untouched basket's, or, if both lost money, a higher final value ({rule.Ratio:0.00} against {untouched.Ratio:0.00}; {rule.ReturnPercent:0.00} % against {untouched.ReturnPercent:0.00} %)"),
            Say(higher >= 55m, $"mark 4: higher final value than untouched in at least 55 % of {all.Length} random baskets ({higher:0.0} %)"),
            Say(calmer >= 70m, $"mark 5: lower drawdown than untouched in at least 70 % of them ({calmer:0.0} %)"),
            Say(without.Multiple > withoutStill.Multiple, $"mark 6: without {market.Coins[best]}, its best coin, a higher final value than untouched ({without.ReturnPercent:0.00} % against {withoutStill.ReturnPercent:0.00} %)"),
            Say(cost <= 0.03 * harvest, $"mark 7: costs at most 3 % of the harvest ({100 * cost / harvest:0.00} %)"),
            Say(rule.Multiple > 1m, $"mark 8: ends above its start ({rule.ReturnPercent:0.00} %)"),
        ];
        Print($"{marks.Count(m => m)} of 8 marks met; the proof {(proof ? "held" : "DID NOT HOLD")}");
        return proof ? 0 : 1;
    }

    private static Performance Of(SavedRun run) => Performance.Of(run.Plan.Balance, run.Equity.OrderBy(p => p.Key).Select(p => p.Value));
}
