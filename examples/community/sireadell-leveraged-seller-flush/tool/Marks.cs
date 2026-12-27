using System.Globalization;

namespace Sireadell.SellerFlush.Tool;

/// <summary>The seven pass marks of the frozen notes. A trade's result is its net after fees in percent of its entry value.</summary>
internal static class Marks
{
    private static readonly string[] Sets = ["discZ -2.5 (submitted)", "discZ -1 (weak filter)", "discZ -2", "discZ -3", "fallZ -1.75", "fallZ -2.25", "holdBars 12", "holdBars 48", "atrMult 2", "atrMult 4"];
    private static readonly DateTimeOffset Cut = new(2023, 7, 1, 0, 0, 0, TimeSpan.Zero);

    public static int Run(Dictionary<string, string> options)
    {
        string root = options.GetValueOrDefault("reports") ?? throw new ArgumentException("--reports is required.");
        Outcome[] rule = new Outcome[Sets.Length];
        Outcome[] control = new Outcome[Sets.Length];
        for (int i = 0; i < Sets.Length; i++)
        {
            rule[i] = Results.Read(root, "flush-base", i);
            control[i] = Results.Read(root, "flush-control", i);
            Print(Sets[i] + ", rule", rule[i]);
            Print(Sets[i] + ", control", control[i]);
        }

        Print("market entry, rule", Results.Read(root, "flush-market", 0));
        Outcome main = rule[0];
        decimal gap = Mean(main.Trades) - Mean(control[0].Trades);
        decimal early = Mean(main.Trades.Where(t => t.Closed < Cut).ToList());
        decimal late = Mean(main.Trades.Where(t => t.Closed >= Cut).ToList());
        decimal earlyControl = Mean(control[0].Trades.Where(t => t.Closed < Cut).ToList());
        decimal lateControl = Mean(control[0].Trades.Where(t => t.Closed >= Cut).ToList());
        decimal trimmed = Mean(main.Trades.OrderBy(t => t.Percent).SkipLast(3).ToList());
        int[] neighbours = [2, 3, 4, 5, 6, 7, 8, 9];
        int beat = neighbours.Count(i => Mean(rule[i].Trades) > Mean(control[i].Trades));
        Console.WriteLine();
        Mark(1, main.Trades.Count >= 40, $"{main.Trades.Count} closed trades (at least 40 wanted; fewer is 'not enough evidence')");
        Mark(2, Mean(main.Trades) > 0m, $"average net result per trade {Mean(main.Trades):0.000} %");
        Mark(3, gap >= 0.30m, $"average minus control {gap:+0.000;-0.000} points (at least +0.30 wanted; control {Mean(control[0].Trades):0.000} %, {control[0].Trades.Count} trades)");
        Mark(4, early > earlyControl && late > lateControl, $"to June 2023 {early:0.000} % against {earlyControl:0.000} %, from July 2023 {late:0.000} % against {lateControl:0.000} %");
        Mark(5, trimmed > 0m, $"average without the best 3 trades {trimmed:0.000} %");
        Mark(6, main.Drawdown <= 10m, $"maximum drawdown {main.Drawdown:0.00} % (at most 10 wanted)");
        Mark(7, beat >= 6, $"{beat} of 8 neighbours beat the matching control (at least 6 wanted)");
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"unfilled entry orders, submitted run: {main.Unfilled} of {main.Buys}"));
        return 0;
    }

    private static void Print(string name, Outcome o) => Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
        $"{name,-32} closed {o.Trades.Count,3}  average {Mean(o.Trades),7:0.000} %  return {o.Return,7:0.00} %  drawdown {o.Drawdown,5:0.00} %  unfilled {o.Unfilled}"));

    private static decimal Mean(List<Trade> trades) => trades.Count == 0 ? 0m : trades.Average(t => t.Percent);

    private static void Mark(int number, bool passed, FormattableString text) =>
        Console.WriteLine($"{(passed ? "PASS" : "FAIL")} mark {number}: {text.ToString(CultureInfo.InvariantCulture)}");
}
